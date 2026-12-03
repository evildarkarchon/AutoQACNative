using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Dual-side candidate-ITM safety validator that deserializes isolated single-record slices on both
/// target and Master sides via cached compiled <c>T.CreateFromBinary(MutagenFrame)</c> delegates with
/// <see cref="ParsingMeta.ThrowOnUnknown"/> set to <c>true</c>. Any unknown/unmapped subrecord or
/// isolated parse error demotes the candidate safely to non-ITM with a structured <see cref="CleaningWarning"/>.
/// </summary>
public sealed class CandidateItmUnknownSubrecordValidator : ICandidateItmUnknownSubrecordValidator
{
    private readonly ConcurrentDictionary<Type, Func<MutagenFrame, IMajorRecordGetter>?> _factoryCache = new();

    public CandidateItmValidationResult Validate(
        IMajorRecordGetter candidateRecord,
        IReadOnlyList<RawRecordValidationSlice> slices)
    {
        ArgumentNullException.ThrowIfNull(candidateRecord);
        ArgumentNullException.ThrowIfNull(slices);

        if (slices.Count == 0)
        {
            return CandidateItmValidationResult.Safe;
        }

        var recordClassType = candidateRecord.Registration.ClassType;
        var factory = _factoryCache.GetOrAdd(recordClassType, CompileCreateFromBinaryFactory);

        if (factory is null)
        {
            var fallbackSignature = ExtractSignature(slices[0].RawRecordBytes.Span, candidateRecord.Registration.Name);
            var identity = candidateRecord.FormKey.ToRecordIdentity(fallbackSignature, candidateRecord.EditorID);
            return new CandidateItmValidationResult(
                IsSafeToRemove: false,
                Warning: new CleaningWarning(
                    Category: CleaningWarningCategory.RecordParseSkipped,
                    Message: $"Record {identity.DisplayLabel} cannot be validated with ThrowOnUnknown=true because '{recordClassType.Name}' exposes no compatible CreateFromBinary factory; preserved safely as non-ITM.",
                    Record: identity));
        }

        for (var i = 0; i < slices.Count; i++)
        {
            var slice = slices[i];
            ArgumentNullException.ThrowIfNull(slice);

            var signature = ExtractSignature(slice.RawRecordBytes.Span, candidateRecord.Registration.Name);
            var identity = candidateRecord.FormKey.ToRecordIdentity(signature, candidateRecord.EditorID);

            if (slice.RawRecordBytes.IsEmpty)
            {
                return new CandidateItmValidationResult(
                    IsSafeToRemove: false,
                    Warning: new CleaningWarning(
                        Category: CleaningWarningCategory.RecordParseSkipped,
                        Message: $"Empty binary slice for {identity.DisplayLabel} ({slice.SliceRole} in '{slice.SourceModKey.FileName}'); preserved safely as non-ITM.",
                        Record: identity));
            }

            try
            {
                var constants = GameConstants.Get(slice.Release);
                var meta = new ParsingMeta(constants, slice.SourceModKey, slice.MasterReferences)
                {
                    ThrowOnUnknown = true,
                    LinkCache = slice.ScopedLinkCache,
                    StringsLookup = slice.StringsLookup,
                    RecordInfoCache = slice.RecordInfoCache,
                    ModHeaderVersion = slice.ModHeaderVersion,
                    InWorldspace = slice.InWorldspace
                };

                var memorySlice = ToReadOnlyMemorySlice(slice.RawRecordBytes);
                using var stream = new MutagenMemoryReadStream(memorySlice, meta);
                var frame = new MutagenFrame(stream);
                _ = factory(frame);
            }
            catch (Exception ex) when (IsRecoverableRecordValidationException(ex, out var subrecordException))
            {
                if (subrecordException is not null)
                {
                    var unknownSig = subrecordException.Subrecord.Type;
                    return new CandidateItmValidationResult(
                        IsSafeToRemove: false,
                        Warning: new CleaningWarning(
                            Category: CleaningWarningCategory.UnknownSubrecordPreserved,
                            Message: $"Preserved candidate ITM {identity.DisplayLabel}: unknown/unmapped subrecord '{unknownSig}' encountered during {slice.SliceRole} validation in '{slice.SourceModKey.FileName}'.",
                            Record: identity,
                            Detail: subrecordException.Message));
                }

                return new CandidateItmValidationResult(
                    IsSafeToRemove: false,
                    Warning: new CleaningWarning(
                        Category: CleaningWarningCategory.RecordParseSkipped,
                        Message: $"Preserved candidate ITM {identity.DisplayLabel}: binary validation failed on {slice.SliceRole} in '{slice.SourceModKey.FileName}' ({ex.GetType().Name}).",
                        Record: identity,
                        Detail: ex.Message));
            }
        }

        return CandidateItmValidationResult.Safe;
    }

    private static Func<MutagenFrame, IMajorRecordGetter>? CompileCreateFromBinaryFactory(Type classType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        var methods = classType.GetMethods(flags);

        MethodInfo? twoParamMethod = null;
        MethodInfo? oneParamMethod = null;

        for (var i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            if (!m.Name.Equals("CreateFromBinary", StringComparison.Ordinal)
                || m.IsGenericMethod
                || !typeof(IMajorRecordGetter).IsAssignableFrom(m.ReturnType))
            {
                continue;
            }

            var parameters = m.GetParameters();
            if (parameters.Length == 2
                && parameters[0].ParameterType == typeof(MutagenFrame)
                && parameters[1].ParameterType == typeof(TypedParseParams))
            {
                if (twoParamMethod is null || m.DeclaringType == classType)
                {
                    twoParamMethod = m;
                }
            }
            else if (parameters.Length == 1 && parameters[0].ParameterType == typeof(MutagenFrame))
            {
                if (oneParamMethod is null || m.DeclaringType == classType)
                {
                    oneParamMethod = m;
                }
            }
        }

        var frameParam = Expression.Parameter(typeof(MutagenFrame), "frame");
        if (twoParamMethod is not null)
        {
            var call = Expression.Call(twoParamMethod, frameParam, Expression.Default(typeof(TypedParseParams)));
            var cast = Expression.Convert(call, typeof(IMajorRecordGetter));
            return Expression.Lambda<Func<MutagenFrame, IMajorRecordGetter>>(cast, frameParam).Compile();
        }

        if (oneParamMethod is not null)
        {
            var call = Expression.Call(oneParamMethod, frameParam);
            var cast = Expression.Convert(call, typeof(IMajorRecordGetter));
            return Expression.Lambda<Func<MutagenFrame, IMajorRecordGetter>>(cast, frameParam).Compile();
        }

        return null;
    }

    private static bool IsRecoverableRecordValidationException(
        Exception ex,
        out SubrecordException? subrecordException)
    {
        subrecordException = FindSubrecordException(ex);
        if (subrecordException is not null)
        {
            return true;
        }

        return ex is RecordException
            or MissingRecordException
            or MalformedDataException
            or EndOfStreamException
            or ArgumentException
            or ArgumentOutOfRangeException
            or InvalidDataException
            or OverflowException;
    }

    private static SubrecordException? FindSubrecordException(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is SubrecordException subEx)
            {
                return subEx;
            }
        }

        return null;
    }

    private static ReadOnlyMemorySlice<byte> ToReadOnlyMemorySlice(ReadOnlyMemory<byte> memory)
        => MemoryMarshal.TryGetArray(memory, out var segment) && segment.Array is not null
            ? new ReadOnlyMemorySlice<byte>(segment.Array, segment.Offset, segment.Count)
            : new ReadOnlyMemorySlice<byte>(memory.ToArray());

    private static string ExtractSignature(ReadOnlySpan<byte> rawBytes, string fallbackName)
    {
        if (rawBytes.Length >= 4)
        {
            var isPrintableAscii = true;
            for (var i = 0; i < 4; i++)
            {
                if (rawBytes[i] < 0x20 || rawBytes[i] > 0x7E)
                {
                    isPrintableAscii = false;
                    break;
                }
            }

            if (isPrintableAscii)
            {
                return Encoding.ASCII.GetString(rawBytes.Slice(0, 4));
            }
        }

        return fallbackName;
    }
}
