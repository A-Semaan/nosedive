using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Nosedive.Core.Accessibility;
using Nosedive.Core.Geometry;
using Nosedive.Core.Protocol;
using Nosedive.Core.Session;
using Nosedive.Windows.Interop;

namespace Nosedive.Windows.Automation;

/// <summary>
/// UI Automation (FlaUI, UIA3) for the bound target app only. Reads one cached subtree per
/// window; password fields and everything under them are marked secure and never read.
/// Acting uses patterns (Invoke, Toggle, SelectionItem, ExpandCollapse, Value), so the pointer
/// never moves; when an element has no usable pattern the caller falls back to SendInput.
/// </summary>
internal sealed class UiaAccessibility : IAccessibilitySource, IDisposable
{
    private const int MaxNodes = 3_000;
    private readonly UIA3Automation _automation = new();

    public Task<IReadOnlyList<AxNode>> SnapshotAsync(TargetApp target, CancellationToken ct) => Task.Run(() => Snapshot(target, ct), ct);

    public Task<AxFocus?> FocusedAsync(TargetApp target, CancellationToken ct) => Task.Run(() =>
    {
        var focused = _automation.FocusedElement();
        if (focused is null || focused.Properties.ProcessId.ValueOrDefault != target.ProcessId)
        {
            return null;
        }

        var role = UiaRoles.FromControlType(ToUiaId(focused.Properties.ControlType.ValueOrDefault));
        var title = focused.Properties.Name.ValueOrDefault ?? focused.Properties.HelpText.ValueOrDefault ?? "";
        return new AxFocus(role, title);
    }, ct);

    public Task<string> ActAsync(TargetApp target, AxNode element, AxAction action, bool background, CancellationToken ct) => Task.Run(() =>
    {
        if (element.IsSecure || element.Handle is not AutomationElement e)
        {
            throw new InputRefusedException("bad_command", "bad_command: secure text fields are never read or typed by element");
        }

        if (e.Properties.ProcessId.ValueOrDefault != target.ProcessId)
        {
            throw new InputRefusedException(ClientErrors.OffTargetElement);
        }

        var p = e.Patterns;
        switch (action.Kind)
        {
            case AxActionKind.Focus:
                e.Focus();
                return ObservedVia.AxFocus;
            case AxActionKind.Press when p.Invoke.IsSupported:
                p.Invoke.Pattern.Invoke();
                return ObservedVia.AxPress;
            case AxActionKind.Press when p.Toggle.IsSupported:
                p.Toggle.Pattern.Toggle();
                return ObservedVia.AxPress;
            case AxActionKind.Press when p.SelectionItem.IsSupported:
                p.SelectionItem.Pattern.Select();
                return ObservedVia.AxPress;
            case AxActionKind.Press when p.ExpandCollapse.IsSupported:
                var state = p.ExpandCollapse.Pattern.ExpandCollapseState.ValueOrDefault;
                if (state == ExpandCollapseState.Expanded)
                {
                    p.ExpandCollapse.Pattern.Collapse();
                }
                else
                {
                    p.ExpandCollapse.Pattern.Expand();
                }

                return ObservedVia.AxPress;
            case AxActionKind.Press when UiaRoles.IsTextInput(element.Role) && !background:
                e.Focus();
                return ObservedVia.AxFocus;
            case AxActionKind.Press when p.LegacyIAccessible.IsSupported:
                p.LegacyIAccessible.Pattern.DoDefaultAction();
                return ObservedVia.AxPress;
            case AxActionKind.Insert when p.Value.IsSupported && !p.Value.Pattern.IsReadOnly.ValueOrDefault:
                var current = p.Value.Pattern.Value.ValueOrDefault ?? "";
                p.Value.Pattern.SetValue(current + action.Text);
                return ObservedVia.AxValue;
            default:
                throw new InputRefusedException("bad_command", "bad_command: the element has no UI Automation action for this; use coordinates");
        }
    }, ct);

    public void Dispose() => _automation.Dispose();

    /// <summary>FlaUI's ControlType enum to the UIA control type id (UIA_*ControlTypeId).</summary>
    internal static int ToUiaId(ControlType t) => t switch
    {
        ControlType.Button => UiaRoles.Button,
        ControlType.Calendar => UiaRoles.Calendar,
        ControlType.CheckBox => UiaRoles.CheckBox,
        ControlType.ComboBox => UiaRoles.ComboBox,
        ControlType.Edit => UiaRoles.Edit,
        ControlType.Hyperlink => UiaRoles.Hyperlink,
        ControlType.Image => UiaRoles.Image,
        ControlType.ListItem => UiaRoles.ListItem,
        ControlType.List => UiaRoles.List,
        ControlType.Menu => UiaRoles.Menu,
        ControlType.MenuBar => UiaRoles.MenuBar,
        ControlType.MenuItem => UiaRoles.MenuItem,
        ControlType.ProgressBar => UiaRoles.ProgressBar,
        ControlType.RadioButton => UiaRoles.RadioButton,
        ControlType.ScrollBar => UiaRoles.ScrollBar,
        ControlType.Slider => UiaRoles.Slider,
        ControlType.Spinner => UiaRoles.Spinner,
        ControlType.StatusBar => UiaRoles.StatusBar,
        ControlType.Tab => UiaRoles.Tab,
        ControlType.TabItem => UiaRoles.TabItem,
        ControlType.Text => UiaRoles.Text,
        ControlType.ToolBar => UiaRoles.ToolBar,
        ControlType.ToolTip => UiaRoles.ToolTip,
        ControlType.Tree => UiaRoles.Tree,
        ControlType.TreeItem => UiaRoles.TreeItem,
        ControlType.Custom => UiaRoles.Custom,
        ControlType.Group => UiaRoles.Group,
        ControlType.Thumb => UiaRoles.Thumb,
        ControlType.DataGrid => UiaRoles.DataGrid,
        ControlType.DataItem => UiaRoles.DataItem,
        ControlType.Document => UiaRoles.Document,
        ControlType.SplitButton => UiaRoles.SplitButton,
        ControlType.Window => UiaRoles.Window,
        ControlType.Pane => UiaRoles.Pane,
        ControlType.Header => UiaRoles.Header,
        ControlType.HeaderItem => UiaRoles.HeaderItem,
        ControlType.Table => UiaRoles.Table,
        ControlType.TitleBar => UiaRoles.TitleBar,
        ControlType.Separator => UiaRoles.Separator,
        _ => UiaRoles.Custom,
    };

    private IReadOnlyList<AxNode> Snapshot(TargetApp target, CancellationToken ct)
    {
        var roots = new List<AxNode>();
        var count = 0;
        foreach (var window in Win32Windows.TopLevel(target.ProcessId))
        {
            ct.ThrowIfCancellationRequested();
            AutomationElement? root;
            try
            {
                root = _automation.FromHandle(window.Handle);
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TimeoutException)
            {
                continue; // a window that won't answer (slow Electron/Chromium trees): skip it
            }

            if (Walk(root, target.ProcessId, underPassword: false, ref count, ct) is { } node)
            {
                roots.Add(node);
            }
        }

        return roots;
    }

    private AxNode? Walk(AutomationElement e, int pid, bool underPassword, ref int count, CancellationToken ct)
    {
        if (++count > MaxNodes || ct.IsCancellationRequested)
        {
            return null;
        }

        var props = e.Properties;
        var controlType = props.ControlType.ValueOrDefault;
        var typeId = ToUiaId(controlType);
        var isPassword = props.IsPassword.ValueOrDefault;
        var secure = isPassword || underPassword;
        var r = props.BoundingRectangle.ValueOrDefault;
        string? value = null;
        if (UiaRoles.ReadsValue(typeId, isPassword, underPassword) && e.Patterns.Value.TryGetPattern(out var vp))
        {
            value = vp.Value.ValueOrDefault;
        }

        var children = new List<AxNode>();
        if (!secure)
        {
            foreach (var child in e.FindAllChildren())
            {
                if (Walk(child, pid, secure, ref count, ct) is { } c)
                {
                    children.Add(c);
                }
            }
        }

        return new AxNode
        {
            Role = UiaRoles.FromControlType(typeId),
            Title = props.Name.ValueOrDefault,
            Label = props.HelpText.ValueOrDefault,
            AutomationId = props.AutomationId.ValueOrDefault,
            Value = secure ? null : value,
            Enabled = props.IsEnabled.ValueOrDefault,
            IsSecure = secure,
            IsOffscreen = props.IsOffscreen.ValueOrDefault,
            ProcessId = props.ProcessId.ValueOrDefault,
            Bounds = new PhysicalRect(r.X, r.Y, r.Width, r.Height),
            Children = children,
            Handle = secure ? null : e,
        };
    }
}
