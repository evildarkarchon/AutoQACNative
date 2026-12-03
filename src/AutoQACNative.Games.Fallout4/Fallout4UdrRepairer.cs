using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.Udr;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Games.Fallout4;

/// <summary>
/// Fallout 4 placed-reference UDR repairer and single-record uncompressed serializer.
/// Implements exact xEdit QAC rules across all 10 Fallout 4 placed-reference signatures
/// (<c>REFR</c>, <c>ACHR</c>, <c>PGRE</c>, <c>PMIS</c>, <c>PARW</c>, <c>PBAR</c>,
/// <c>PBEA</c>, <c>PCON</c>, <c>PFLA</c>, <c>PHZD</c>) plus defensive deleted <c>NAVM</c> skip.
/// </summary>
internal sealed class Fallout4UdrRepairer
{
    private static readonly FormKey Fallout4PlayerRefFormKey =
        new(Mutagen.Bethesda.Fallout4.Constants.Fallout4, UdrConstants.PlayerRefFormId);

    private readonly ISingleRecordUdrSerializer _serializer;

    public Fallout4UdrRepairer(ISingleRecordUdrSerializer? serializer = null)
    {
        _serializer = serializer ?? new SingleRecordUdrSerializer();
    }

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter? winningMasterRecord,
        ILinkCache scopedLinkCache,
        UdrRepairContext context,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        ArgumentNullException.ThrowIfNull(deletedRecord);
        ArgumentNullException.ThrowIfNull(scopedLinkCache);
        ArgumentNullException.ThrowIfNull(context);

        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;

        if (!UdrPreCheckHelper.TryValidatePreconditions(
                deletedRecord,
                winningMasterRecord,
                context,
                out _,
                out var identity,
                out var earlyOutcome))
        {
            return earlyOutcome!;
        }

        // 1. Pre-validate winning Master raw binary slice (ThrowOnUnknown = true) BEFORE touching lazy overlay properties
        var sliceFailure = _serializer.PreValidateWinningMasterSlice(
            winningMasterRecord!,
            identity,
            context.WinningMasterValidationSlice,
            context.PassNumber);
        if (sliceFailure is not null)
        {
            return sliceFailure;
        }

        // 2. Guard lazy winning Master overlay reads & DeepCopy against isolated binary parse failures (Issue #5 §5)
        Fallout4MajorRecord? copy;
        try
        {
            if (!TryVerifyBaseRecordResolvable(winningMasterRecord!, scopedLinkCache, out var isSupportedPlacedType, out var unresolvedBaseKey))
            {
                if (!isSupportedPlacedType)
                {
                    return new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
                }

                return UdrPreCheckHelper.CreateDanglingBaseOutcome(identity, unresolvedBaseKey, context.PassNumber);
            }

            // Localized PlacedObject.MapMarker (FULL) guard
            // In Fallout 4, PlacedObjectMapMarker.Name is non-nullable (unconditionally emits FULL whenever MapMarker != null).
            if (context.IsTargetLocalized
                && winningMasterRecord is IPlacedObjectGetter masterPlacedObj
                && masterPlacedObj.MapMarker is not null)
            {
                return UdrPreCheckHelper.CreateLocalizedMapMarkerOutcome(
                    identity,
                    context.TargetModKey,
                    context.PassNumber);
            }

            copy = CreateDeepCopy(winningMasterRecord!);
        }
        catch (Exception ex) when (UdrPreCheckHelper.IsRecoverableMasterParseException(ex))
        {
            return UdrPreCheckHelper.CreateMasterParseFailureOutcome(identity, context.PassNumber, ex);
        }

        if (copy is null)
        {
            return new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
        }

        // 3. Apply exact xEdit UDR mutations (wbImplementation.pas:21202-21226)
        //    Note: Fallout 4 IPlaced is an empty marker interface, so dispatch explicitly per concrete base type.
        var isPersistent = UdrPreCheckHelper.IsPersistentReference(copy.MajorRecordFlagsRaw, context);
        copy.MajorRecordFlagsRaw = UdrPreCheckHelper.ApplyUdrFlags(copy.MajorRecordFlagsRaw);

        var playerEnableParent = new EnableParent
        {
            Reference = new FormLink<IPlacedGetter>(Fallout4PlayerRefFormKey),
            Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent
        };

        switch (copy)
        {
            case PlacedObject placedObjCopy:
                if (!isPersistent)
                {
                    var pos = placedObjCopy.Position;
                    placedObjCopy.Position = new P3Float(pos.X, pos.Y, UdrConstants.DefaultTemporaryUdrZ);
                }

                placedObjCopy.TeleportDestination = null;
                placedObjCopy.EnableParent = playerEnableParent;
                break;

            case PlacedNpc placedNpcCopy:
                if (!isPersistent)
                {
                    var pos = placedNpcCopy.Position;
                    placedNpcCopy.Position = new P3Float(pos.X, pos.Y, UdrConstants.DefaultTemporaryUdrZ);
                }

                placedNpcCopy.EnableParent = playerEnableParent;
                break;

            case APlacedTrap placedTrapCopy:
                if (!isPersistent)
                {
                    var pos = placedTrapCopy.Position;
                    placedTrapCopy.Position = new P3Float(pos.X, pos.Y, UdrConstants.DefaultTemporaryUdrZ);
                }

                placedTrapCopy.EnableParent = playerEnableParent;
                break;

            default:
                return new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
        }

        // 4. Guard transitive FormKeys and serialize uncompressed (winning Master slice already pre-validated in step 1)
        return _serializer.TrySerialize(
            repairedRecord: copy,
            winningMasterRecord: winningMasterRecord!,
            release: GameRelease.Fallout4,
            targetMasterReferences: context.TargetMasterReferences,
            identity: identity,
            winningMasterValidationSlice: null,
            passNumber: context.PassNumber,
            modHeaderVersion: context.TargetModHeaderVersion,
            out serializedRecordBytes);
    }

    private static bool TryVerifyBaseRecordResolvable(
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out bool isSupportedPlacedType,
        out FormKey unresolvedBaseKey)
    {
        isSupportedPlacedType = true;

        switch (winningMasterRecord)
        {
            case IPlacedObjectGetter placedObj:
            {
                var fk = placedObj.Base.FormKey;
                if (fk.IsNull || !scopedLinkCache.TryResolve<IPlaceableObjectGetter>(fk, out _))
                {
                    unresolvedBaseKey = fk;
                    return false;
                }

                unresolvedBaseKey = FormKey.Null;
                return true;
            }

            case IPlacedNpcGetter placedNpc:
            {
                var fk = placedNpc.Base.FormKey;
                if (fk.IsNull || !scopedLinkCache.TryResolve<INpcGetter>(fk, out _))
                {
                    unresolvedBaseKey = fk;
                    return false;
                }

                unresolvedBaseKey = FormKey.Null;
                return true;
            }

            case IPlacedHazardGetter placedHazard:
            {
                var fk = placedHazard.Hazard.FormKey;
                if (fk.IsNull || !scopedLinkCache.TryResolve<IHazardGetter>(fk, out _))
                {
                    unresolvedBaseKey = fk;
                    return false;
                }

                unresolvedBaseKey = FormKey.Null;
                return true;
            }

            case IPlacedTrapGetter placedTrap:
                return TryResolveProjectile(placedTrap.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            case IPlacedMissileGetter placedMissile:
                return TryResolveProjectile(placedMissile.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            case IPlacedArrowGetter placedArrow:
                return TryResolveProjectile(placedArrow.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            case IPlacedBarrierGetter placedBarrier:
                return TryResolveProjectile(placedBarrier.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            case IPlacedBeamGetter placedBeam:
                return TryResolveProjectile(placedBeam.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            case IPlacedConeGetter placedCone:
                return TryResolveProjectile(placedCone.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            case IPlacedFlameGetter placedFlame:
                return TryResolveProjectile(placedFlame.Projectile.FormKey, scopedLinkCache, out unresolvedBaseKey);

            default:
                isSupportedPlacedType = false;
                unresolvedBaseKey = FormKey.Null;
                return false;
        }
    }

    private static bool TryResolveProjectile(
        FormKey projectileKey,
        ILinkCache scopedLinkCache,
        out FormKey unresolvedBaseKey)
    {
        if (projectileKey.IsNull || !scopedLinkCache.TryResolve<IProjectileGetter>(projectileKey, out _))
        {
            unresolvedBaseKey = projectileKey;
            return false;
        }

        unresolvedBaseKey = FormKey.Null;
        return true;
    }

    private static Fallout4MajorRecord? CreateDeepCopy(IMajorRecordGetter winningMasterRecord)
        => winningMasterRecord switch
        {
            IPlacedObjectGetter obj => obj.DeepCopy(),
            IPlacedNpcGetter npc => npc.DeepCopy(),
            IPlacedTrapGetter trap => trap.DeepCopy(),
            IPlacedMissileGetter missile => missile.DeepCopy(),
            IPlacedArrowGetter arrow => arrow.DeepCopy(),
            IPlacedBarrierGetter barrier => barrier.DeepCopy(),
            IPlacedBeamGetter beam => beam.DeepCopy(),
            IPlacedConeGetter cone => cone.DeepCopy(),
            IPlacedFlameGetter flame => flame.DeepCopy(),
            IPlacedHazardGetter hazard => hazard.DeepCopy(),
            _ => null
        };
}
