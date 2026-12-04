using System.Text;
using AutoQACNative.App.Accessibility;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Shouldly;

namespace AutoQACNative.App.Tests.Accessibility;

/// <summary>
/// Reusable visual-tree accessibility auditor for headless Avalonia UI verification.
/// Traverses rendered visual trees (including open <see cref="Popup"/> and overlay subtrees)
/// and reports exact control types, names, and visual ancestor paths on any violation.
/// </summary>
public static class VisualTreeAccessibilityAuditor
{
    private const string AppNamespacePrefix = "AutoQACNative.App";

    public sealed record AuditViolation(
        string Rule,
        string ControlType,
        string? ControlName,
        string VisualPath,
        string Message)
    {
        public override string ToString()
            => $"[{Rule}] {ControlType} ({ControlName ?? "(unnamed)"}): {Message}\n    Path: {VisualPath}";
    }

    public sealed record AuditReport(
        int InspectedVisualCount,
        int InspectedInteractiveControlCount,
        int InspectedDecorativeIconCount,
        int InspectedLandmarkCount,
        int InspectedHeadingCount,
        IReadOnlyList<AuditViolation> Violations)
    {
        public bool IsClean => Violations.Count == 0;

        public string FormatFailureReport(string surfaceName)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Visual-tree accessibility audit failed for '{surfaceName}' with {Violations.Count} violation(s) " +
                          $"(inspected {InspectedVisualCount} visuals, {InspectedInteractiveControlCount} focusable interactive controls, " +
                          $"{InspectedDecorativeIconCount} decorative icons, {InspectedLandmarkCount} landmarks, {InspectedHeadingCount} headings):");
            foreach (var violation in Violations)
            {
                sb.AppendLine($"  - {violation}");
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// Audits the full rendered visual tree starting at <paramref name="root"/> plus any additional
    /// open popup/flyout visual roots, and throws a formatted assertion failure if any violation is found.
    /// </summary>
    public static AuditReport AssertAccessible(
        Visual root,
        string surfaceName,
        params Visual?[] additionalRoots)
    {
        var report = Audit(root, additionalRoots);
        report.Violations.ShouldBeEmpty(report.FormatFailureReport(surfaceName));
        return report;
    }

    /// <summary>
    /// Walks <paramref name="root"/> (and any open <see cref="Popup"/> / overlay roots) and returns
    /// all discovered accessibility violations without throwing.
    /// </summary>
    public static AuditReport Audit(Visual root, params Visual?[] additionalRoots)
    {
        ArgumentNullException.ThrowIfNull(root);

        var visited = new HashSet<Visual>(ReferenceEqualityComparer.Instance);
        var visualOrder = new List<Visual>();
        var popupParentMap = new Dictionary<Visual, Visual>(ReferenceEqualityComparer.Instance);

        void Traverse(Visual node)
        {
            if (!visited.Add(node))
            {
                return;
            }

            visualOrder.Add(node);

            if (node is Popup { IsOpen: true } openPopup)
            {
                if (openPopup.Child is Visual popupChild)
                {
                    TraverseExternalRoot(popupChild, openPopup);
                }
            }

            if (node is Button { Flyout: { IsOpen: true } openFlyout } flyoutOwner)
            {
                if (openFlyout is MenuFlyout menuFlyout)
                {
                    foreach (var item in menuFlyout.Items.OfType<Visual>())
                    {
                        TraverseExternalRoot(item, flyoutOwner);
                    }
                }
                else if (openFlyout is Flyout contentFlyout && contentFlyout.Content is Visual flyoutContent)
                {
                    TraverseExternalRoot(flyoutContent, flyoutOwner);
                }
            }

            if (node is Control { ContextMenu: { IsOpen: true } openContextMenu } contextMenuOwner)
            {
                foreach (var item in openContextMenu.Items.OfType<Visual>())
                {
                    TraverseExternalRoot(item, contextMenuOwner);
                }
            }

            foreach (var child in node.GetVisualChildren())
            {
                Traverse(child);
            }
        }

        void TraverseExternalRoot(Visual visualInPopup, Visual logicalOwner)
        {
            var popupHost = FindNearestPopupHost(visualInPopup);
            if (popupHost is not null)
            {
                if (popupHost.GetVisualParent() is null && !popupParentMap.ContainsKey(popupHost))
                {
                    popupParentMap[popupHost] = logicalOwner;
                }

                Traverse(popupHost);
                return;
            }

            if (visualInPopup.GetVisualParent() is null && !popupParentMap.ContainsKey(visualInPopup))
            {
                popupParentMap[visualInPopup] = logicalOwner;
            }

            Traverse(visualInPopup);
        }

        Traverse(root);

        if (root is TopLevel topLevel && OverlayLayer.GetOverlayLayer(topLevel) is { } overlayLayer)
        {
            Traverse(overlayLayer);
        }

        foreach (var extraRoot in additionalRoots)
        {
            if (extraRoot is not null)
            {
                Traverse(extraRoot);
            }
        }

        var violations = new List<AuditViolation>();
        var interactiveCount = 0;
        var decorativeIconCount = 0;
        var landmarkCount = 0;
        var headingCount = 0;

        foreach (var visual in visualOrder)
        {
            // 1. Focusable interactive controls: Button, ToggleButton, TextBox, ComboBox, CheckBox
            if (visual is Control control && IsAuditedInteractiveControl(control))
            {
                if (control.IsVisible && control.IsEffectivelyVisible && control.Focusable)
                {
                    interactiveCount++;
                    AuditInteractiveControl(control, popupParentMap, violations);
                }
            }

            // 2. Decorative icons (PathIcon, FontIcon, SymbolIcon, decorative Path / glyph TextBlock)
            if (IsDecorativeIconCandidate(visual, out var iconDescription))
            {
                decorativeIconCount++;
                AuditDecorativeIcon(visual, iconDescription, popupParentMap, violations);
            }

            // 3. Landmark and HeadingLevel metadata invariants
            if (visual is StyledElement styledElement)
            {
                if (AutomationProperties.GetLandmarkType(styledElement) is { } landmarkType)
                {
                    landmarkCount++;
                    AuditLandmark(styledElement, visual, landmarkType, popupParentMap, violations);
                }

                var headingLevel = AutomationProperties.GetHeadingLevel(styledElement);
                if (headingLevel != 0)
                {
                    headingCount++;
                    AuditHeading(styledElement, visual, headingLevel, popupParentMap, violations);
                }
            }
        }

        return new AuditReport(
            InspectedVisualCount: visualOrder.Count,
            InspectedInteractiveControlCount: interactiveCount,
            InspectedDecorativeIconCount: decorativeIconCount,
            InspectedLandmarkCount: landmarkCount,
            InspectedHeadingCount: headingCount,
            Violations: violations);
    }

    /// <summary>
    /// Asserts that a specific primary landmark element exposes the expected <see cref="AutomationLandmarkType"/>,
    /// <see cref="AccessibilityView.Control"/>, and a non-empty accessible name.
    /// </summary>
    public static void AssertLandmark(
        StyledElement? element,
        AutomationLandmarkType expectedLandmarkType,
        string description)
    {
        element.ShouldNotBeNull($"Expected landmark '{description}' to exist in the visual tree.");
        AutomationProperties.GetLandmarkType(element!).ShouldBe(
            expectedLandmarkType,
            $"Landmark '{description}' ({element!.GetType().Name} '{element.Name ?? "(unnamed)"}') must expose LandmarkType={expectedLandmarkType}.");
        AutomationProperties.GetAccessibilityView(element).ShouldBe(
            AccessibilityView.Control,
            $"Landmark '{description}' ({element.GetType().Name} '{element.Name ?? "(unnamed)"}') must expose AccessibilityView=Control for Windows Narrator.");

        var autoName = AutomationProperties.GetName(element);
        var labeledBy = AutomationProperties.GetLabeledBy(element);
        (string.IsNullOrWhiteSpace(autoName) && labeledBy is null).ShouldBeFalse(
            $"Landmark '{description}' ({element.GetType().Name} '{element.Name ?? "(unnamed)"}') must expose a non-empty AutomationProperties.Name or LabeledBy.");
    }

    /// <summary>
    /// Asserts that a specific heading element exposes the expected semantic <c>HeadingLevel</c> (1–3)
    /// and non-empty text or accessible name.
    /// </summary>
    public static void AssertHeading(
        StyledElement? element,
        int expectedHeadingLevel,
        string description)
    {
        element.ShouldNotBeNull($"Expected heading '{description}' to exist in the visual tree.");
        AutomationProperties.GetHeadingLevel(element!).ShouldBe(
            expectedHeadingLevel,
            $"Heading '{description}' ({element!.GetType().Name} '{element.Name ?? "(unnamed)"}') must expose HeadingLevel={expectedHeadingLevel}.");

        var hasText = element is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text);
        var hasAutoName = !string.IsNullOrWhiteSpace(AutomationProperties.GetName(element));
        (hasText || hasAutoName).ShouldBeTrue(
            $"Heading '{description}' ({element.GetType().Name} '{element.Name ?? "(unnamed)"}') must expose non-empty visible text or AutomationProperties.Name.");
    }

    public static string BuildVisualPath(
        Visual visual,
        IReadOnlyDictionary<Visual, Visual>? popupParentMap = null)
    {
        var segments = new Stack<string>();
        var seen = new HashSet<Visual>(ReferenceEqualityComparer.Instance);
        Visual? current = visual;
        var guard = 0;

        while (current is not null && guard++ < 128 && seen.Add(current))
        {
            var typeName = current.GetType().Name;
            var name = (current as StyledElement)?.Name;
            var segment = string.IsNullOrWhiteSpace(name) ? typeName : $"{typeName}#{name}";

            if (current is StyledElement styled && styled.TemplatedParent is not null)
            {
                segment += $"[tpl:{styled.TemplatedParent.GetType().Name}]";
            }

            segments.Push(segment);

            var parent = current.GetVisualParent();
            if (parent is null && popupParentMap is not null && popupParentMap.TryGetValue(current, out var popupOwner))
            {
                parent = popupOwner;
            }

            current = parent;
        }

        return string.Join(" > ", segments);
    }

    private static Visual? FindNearestPopupHost(Visual visual)
    {
        Visual? current = visual;
        while (current is not null)
        {
            if (current is OverlayPopupHost or PopupRoot)
            {
                return current;
            }

            current = current.GetVisualParent();
        }

        return null;
    }

    private static bool IsAuditedInteractiveControl(Control control)
        => control is Button or TextBox or ComboBox; // Button includes ToggleButton, CheckBox, RadioButton, RepeatButton.

    private static void AuditInteractiveControl(
        Control control,
        IReadOnlyDictionary<Visual, Visual> popupParentMap,
        List<AuditViolation> violations)
    {
        if (HasExplicitAccessibleLabel(control))
        {
            return;
        }

        // TextBox and ComboBox values/watermarks are NOT accessible labels; they always require Name or LabeledBy.
        if (control is TextBox or ComboBox)
        {
            violations.Add(new AuditViolation(
                Rule: "InteractiveControlAccessibleName",
                ControlType: control.GetType().Name,
                ControlName: control.Name,
                VisualPath: BuildVisualPath(control, popupParentMap),
                Message: $"Focusable {control.GetType().Name} must expose a non-empty AutomationProperties.Name or AutomationProperties.LabeledBy."));
            return;
        }

        // Button / ToggleButton / CheckBox / RadioButton: acceptable if it renders meaningful visible text.
        if (HasVisibleLabelText(control))
        {
            return;
        }

        violations.Add(new AuditViolation(
            Rule: "InteractiveControlAccessibleName",
            ControlType: control.GetType().Name,
            ControlName: control.Name,
            VisualPath: BuildVisualPath(control, popupParentMap),
            Message: $"Focusable {control.GetType().Name} without visible text must expose a non-empty AutomationProperties.Name or AutomationProperties.LabeledBy."));
    }

    private static bool HasExplicitAccessibleLabel(Control control)
    {
        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)))
        {
            return true;
        }

        var labeledBy = AutomationProperties.GetLabeledBy(control);
        if (labeledBy is null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(labeledBy)))
        {
            return true;
        }

        if (labeledBy is TextBlock labelTextBlock && !string.IsNullOrWhiteSpace(labelTextBlock.Text))
        {
            return true;
        }

        if (labeledBy is Visual labeledVisual && HasVisibleLabelText(labeledVisual))
        {
            return true;
        }

        return false;
    }

    private static bool HasVisibleLabelText(Visual root)
    {
        if (root is ContentControl contentControl
            && contentControl.Content is string contentText
            && HasMeaningfulLabelText(contentText))
        {
            return true;
        }

        foreach (var descendant in root.GetVisualDescendants())
        {
            if (descendant is not TextBlock textBlock)
            {
                continue;
            }

            if (!textBlock.IsVisible || !textBlock.IsEffectivelyVisible)
            {
                continue;
            }

            if (AutomationProperties.GetAccessibilityView(textBlock) == AccessibilityView.Raw)
            {
                continue;
            }

            if (IsInsideIconElement(textBlock, root))
            {
                continue;
            }

            if (HasMeaningfulLabelText(textBlock.Text))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideIconElement(Visual node, Visual stopAt)
    {
        var current = node.GetVisualParent();
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is IconElement or FAIconElement)
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    private static bool HasMeaningfulLabelText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            // Exclude Private Use Area icon-font codepoints (U+E000..U+F8FF) and pure punctuation/symbol glyphs.
            if (ch is >= '\uE000' and <= '\uF8FF')
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDecorativeIconCandidate(Visual visual, out string description)
    {
        // Skip internal visuals that already live inside a parent icon element marked AccessibilityView.Raw.
        if (HasRawIconAncestor(visual))
        {
            description = string.Empty;
            return false;
        }

        if (visual is FAIconElement faIcon)
        {
            description = faIcon.GetType().Name;
            return true;
        }

        if (visual is IconElement iconElement)
        {
            description = iconElement.GetType().Name;
            return true;
        }

        if (visual is Avalonia.Controls.Shapes.Path path
            && IsAppAuthoredOrInsideDecorativeSurface(path))
        {
            description = "decorative Path";
            return true;
        }

        if (visual is TextBlock textBlock
            && IsDecorativeGlyphTextBlock(textBlock))
        {
            description = $"decorative glyph TextBlock (\"{textBlock.Text}\")";
            return true;
        }

        description = string.Empty;
        return false;
    }

    private static bool HasRawIconAncestor(Visual visual)
    {
        var current = visual.GetVisualParent();
        while (current is not null)
        {
            if (current is FAIconElement or IconElement)
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    private static bool IsAppAuthoredOrInsideDecorativeSurface(Control control)
    {
        if (control.TemplatedParent is null)
        {
            return true;
        }

        var templatedTypeNamespace = control.TemplatedParent.GetType().Namespace;
        if (templatedTypeNamespace is not null
            && templatedTypeNamespace.StartsWith(AppNamespacePrefix, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool IsDecorativeGlyphTextBlock(TextBlock textBlock)
    {
        if (string.IsNullOrWhiteSpace(textBlock.Text))
        {
            return false;
        }

        if (!IsAppAuthoredOrInsideDecorativeSurface(textBlock))
        {
            return false;
        }

        // Skip text blocks that are the direct ContentPresenter label of an explicitly named button/control
        // unless the text is a PUA icon glyph.
        var trimmed = textBlock.Text.Trim();
        if (ContainsPrivateUseAreaGlyph(trimmed))
        {
            return true;
        }

        // Known purely decorative visual separators / chevron / bullet glyphs authored directly in views/headers/badges.
        return trimmed is "·" or "•" or ">" or "›" or "»" or "▾" or "▼" or "▸" or "▲" or "|";
    }

    private static bool ContainsPrivateUseAreaGlyph(string text)
    {
        foreach (var ch in text)
        {
            if (ch is >= '\uE000' and <= '\uF8FF')
            {
                return true;
            }
        }

        return false;
    }

    private static void AuditDecorativeIcon(
        Visual visual,
        string iconDescription,
        IReadOnlyDictionary<Visual, Visual> popupParentMap,
        List<AuditViolation> violations)
    {
        if (visual is not StyledElement styled)
        {
            return;
        }

        var accessibilityView = AutomationProperties.GetAccessibilityView(styled);
        if (accessibilityView != AccessibilityView.Raw)
        {
            violations.Add(new AuditViolation(
                Rule: "DecorativeIconRawAccessibilityView",
                ControlType: visual.GetType().Name,
                ControlName: styled.Name,
                VisualPath: BuildVisualPath(visual, popupParentMap),
                Message: $"Decorative icon ({iconDescription}) must set AutomationProperties.AccessibilityView=Raw (actual: {accessibilityView})."));
        }
    }

    private static void AuditLandmark(
        StyledElement element,
        Visual visual,
        AutomationLandmarkType landmarkType,
        IReadOnlyDictionary<Visual, Visual> popupParentMap,
        List<AuditViolation> violations)
    {
        var accessibilityView = AutomationProperties.GetAccessibilityView(element);
        if (accessibilityView != AccessibilityView.Control)
        {
            violations.Add(new AuditViolation(
                Rule: "LandmarkAccessibilityView",
                ControlType: element.GetType().Name,
                ControlName: element.Name,
                VisualPath: BuildVisualPath(visual, popupParentMap),
                Message: $"Landmark ({landmarkType}) must set AutomationProperties.AccessibilityView=Control for Windows Narrator (actual: {accessibilityView})."));
        }

        var autoName = AutomationProperties.GetName(element);
        var labeledBy = AutomationProperties.GetLabeledBy(element);
        if (string.IsNullOrWhiteSpace(autoName) && labeledBy is null)
        {
            violations.Add(new AuditViolation(
                Rule: "LandmarkAccessibleName",
                ControlType: element.GetType().Name,
                ControlName: element.Name,
                VisualPath: BuildVisualPath(visual, popupParentMap),
                Message: $"Landmark ({landmarkType}) must expose a non-empty AutomationProperties.Name or AutomationProperties.LabeledBy."));
        }
    }

    private static void AuditHeading(
        StyledElement element,
        Visual visual,
        int headingLevel,
        IReadOnlyDictionary<Visual, Visual> popupParentMap,
        List<AuditViolation> violations)
    {
        if (headingLevel is < AccessibilityHelpers.MinHeadingLevel or > AccessibilityHelpers.MaxHeadingLevel)
        {
            violations.Add(new AuditViolation(
                Rule: "HeadingLevelRange",
                ControlType: element.GetType().Name,
                ControlName: element.Name,
                VisualPath: BuildVisualPath(visual, popupParentMap),
                Message: $"HeadingLevel must be between {AccessibilityHelpers.MinHeadingLevel} and {AccessibilityHelpers.MaxHeadingLevel} (actual: {headingLevel})."));
        }

        if (visual is Control control && control.IsVisible && control.IsEffectivelyVisible)
        {
            var hasText = element is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text);
            var hasAutoName = !string.IsNullOrWhiteSpace(AutomationProperties.GetName(element));
            if (!hasText && !hasAutoName)
            {
                violations.Add(new AuditViolation(
                    Rule: "HeadingAccessibleText",
                    ControlType: element.GetType().Name,
                    ControlName: element.Name,
                    VisualPath: BuildVisualPath(visual, popupParentMap),
                    Message: $"Visible heading (HeadingLevel={headingLevel}) must expose non-empty visible text or AutomationProperties.Name."));
            }
        }
    }
}
