using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.Udr;

public sealed class DeletedNavmeshReporterTests
{
    private static readonly ModKey SkyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");

    [Fact]
    public void TryReportDeletedNavmesh_EmitsOrthogonalFindingAndWarningWithoutModifyingRecord()
    {
        var navmKey = new FormKey(SkyrimEsm, 0x012345);
        var navm = new NavigationMesh(navmKey, SkyrimRelease.SkyrimSE)
        {
            EditorID = "DeletedNavMesh01",
            IsDeleted = true
        };
        var originalFlags = navm.MajorRecordFlagsRaw;

        var reporter = new DeletedNavmeshReporter();

        var reported = reporter.TryReportDeletedNavmesh(navm, passNumber: 1, out var report);

        reported.ShouldBeTrue();
        report.ShouldNotBeNull();

        // Record MUST NOT be modified!
        navm.IsDeleted.ShouldBeTrue();
        navm.MajorRecordFlagsRaw.ShouldBe(originalFlags);

        report.Finding.Category.ShouldBe(CleaningFindingCategory.DeletedNavmesh);
        report.Finding.Action.ShouldBe(CleaningFindingAction.Reported);
        report.Finding.PassNumber.ShouldBe(1);
        report.Finding.Record.ShouldNotBeNull();
        report.Finding.Record.Signature.ShouldBe("NAVM");
        report.Finding.Record.FormId.ShouldBe(0x012345u);
        report.Finding.Record.EditorId.ShouldBe("DeletedNavMesh01");

        report.Warning.Category.ShouldBe(CleaningWarningCategory.DeletedNavmesh);
        report.Warning.PassNumber.ShouldBe(1);
        report.Warning.Record.ShouldBe(report.Finding.Record);
        report.Warning.Message.ShouldContain("NAVM");
    }

    [Fact]
    public void TryReportDeletedNavmesh_IgnoresNonDeletedNavmeshAndDeletedNonNavmeshRecords()
    {
        var reporter = new DeletedNavmeshReporter();

        var liveNavm = new NavigationMesh(new FormKey(SkyrimEsm, 0x012346), SkyrimRelease.SkyrimSE)
        {
            IsDeleted = false
        };
        reporter.TryReportDeletedNavmesh(liveNavm, passNumber: 1, out var liveReport).ShouldBeFalse();
        liveReport.ShouldBeNull();

        var deletedRefr = new PlacedObject(new FormKey(SkyrimEsm, 0x012347), SkyrimRelease.SkyrimSE)
        {
            IsDeleted = true
        };
        reporter.TryReportDeletedNavmesh(deletedRefr, passNumber: 1, out var refrReport).ShouldBeFalse();
        refrReport.ShouldBeNull();
    }

    [Fact]
    public void TryReportDeletedNavmesh_FromHeaderMetadata_ReportsDeletedNavmeshOrthogonally()
    {
        var reporter = new DeletedNavmeshReporter();
        var navmKey = new FormKey(ModKey.FromNameAndExtension("Fallout4.esm"), 0x00ABCD);

        var reported = reporter.TryReportDeletedNavmesh(
            navmKey,
            QacUdrSignatures.NavmeshRecordType,
            isDeleted: true,
            editorId: null,
            passNumber: 2,
            out var report);

        reported.ShouldBeTrue();
        report.ShouldNotBeNull();
        report.Finding.PassNumber.ShouldBe(2);
        report.Finding.Category.ShouldBe(CleaningFindingCategory.DeletedNavmesh);
        report.Finding.Action.ShouldBe(CleaningFindingAction.Reported);
        report.Warning.Category.ShouldBe(CleaningWarningCategory.DeletedNavmesh);
        report.Warning.Record.ShouldNotBeNull();
        report.Warning.Record.OriginatingPlugin.FileName.ShouldBe("Fallout4.esm");
        report.Warning.Record.FormId.ShouldBe(0x00ABCDu);
    }
}
