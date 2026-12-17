using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Finds the element under a point or the focused element via UI Automation (UIA3 through FlaUI).
///
/// Important:
/// - UIA calls go into the target application via COM and can hang if it doesn't respond.
///   So every query runs on the thread pool with a hard timeout; when in doubt, null is returned.
/// - The UIA3Automation object is created on an MTA thread (thread pool), never on the UI thread,
///   so calls aren't marshalled through the WPF dispatcher.
/// </summary>
public sealed class UiAutomationService : IDisposable
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(1500);

    /// <summary>Types that make sense as the "target" of a click. Inner text/image elements are passed up to these.</summary>
    private static readonly HashSet<ControlType> MeaningfulTypes =
    [
        ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.TabItem,
        ControlType.Hyperlink, ControlType.CheckBox, ControlType.RadioButton, ControlType.ListItem,
        ControlType.TreeItem, ControlType.DataItem, ControlType.ComboBox, ControlType.Edit,
        ControlType.HeaderItem, ControlType.Slider, ControlType.Spinner, ControlType.Document,
    ];

    private readonly Lazy<UIA3Automation> _automation = new(CreateAutomation, LazyThreadSafetyMode.ExecutionAndPublication);

    private static UIA3Automation CreateAutomation()
    {
        var automation = new UIA3Automation
        {
            // Target application doesn't respond -> UIA aborts by itself instead of blocking forever.
            ConnectionTimeout = TimeSpan.FromMilliseconds(1000),
            TransactionTimeout = TimeSpan.FromMilliseconds(1000),
        };
        return automation;
    }

    /// <summary>Element under a screen point (physical pixels). null on error/timeout.</summary>
    public Task<UiElementInfo?> GetElementAtAsync(int x, int y) => RunWithTimeout(() =>
    {
        var automation = _automation.Value;
        var element = automation.FromPoint(new System.Drawing.Point(x, y));
        if (element is null) return null;
        var target = FindMeaningfulAncestor(automation, element);

        var info = ToInfo(target);
        // The target has no name, but the originally hit element (e.g. text in the button) does.
        if (string.IsNullOrWhiteSpace(info.Name) && !ReferenceEquals(target, element))
            info.Name = Clean(element.Properties.Name.ValueOrDefault);
        return info;
    });

    /// <summary>Currently focused element (for keyboard input and the password check).</summary>
    public Task<UiElementInfo?> GetFocusedElementAsync() => RunWithTimeout(() =>
    {
        var element = _automation.Value.FocusedElement();
        return element is null ? null : ToInfo(element);
    });

    private static AutomationElement FindMeaningfulAncestor(UIA3Automation automation, AutomationElement element)
    {
        var walker = automation.TreeWalkerFactory.GetControlViewWalker();
        var current = element;
        for (int depth = 0; depth < 4 && current is not null; depth++)
        {
            var type = current.Properties.ControlType.ValueOrDefault;
            if (MeaningfulTypes.Contains(type)) return current;
            if (depth > 0 && type is ControlType.Window or ControlType.Pane) break;
            current = walker.GetParent(current);
        }
        return element;
    }

    private static UiElementInfo ToInfo(AutomationElement element)
    {
        var p = element.Properties;
        var rect = p.BoundingRectangle.ValueOrDefault;
        return new UiElementInfo
        {
            Name = Clean(p.Name.ValueOrDefault),
            ControlType = p.ControlType.ValueOrDefault.ToString(),
            AutomationId = p.AutomationId.ValueOrDefault ?? string.Empty,
            ClassName = p.ClassName.ValueOrDefault ?? string.Empty,
            ScreenBounds = rect.Width > 0 && rect.Height > 0 ? new PixelRect(rect.X, rect.Y, rect.Width, rect.Height) : null,
            IsPassword = p.IsPassword.ValueOrDefault,
        };
    }

    /// <summary>Remove line breaks and shorten overly long names.</summary>
    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > 80 ? text[..79] + "…" : text;
    }

    private static async Task<UiElementInfo?> RunWithTimeout(Func<UiElementInfo?> query)
    {
        var task = Task.Run(query);
        try
        {
            return await task.WaitAsync(QueryTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Info("UI Automation query: timeout.");
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return null;
        }
        catch (Exception ex)
        {
            Log.Info($"UI Automation query failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        if (_automation.IsValueCreated) _automation.Value.Dispose();
    }
}
