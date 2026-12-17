using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using StepTrail.Models;

namespace StepTrail.Services;

/// <summary>
/// Ermittelt per UI Automation (UIA3 über FlaUI) das Element unter einem Punkt bzw. das fokussierte Element.
///
/// Wichtig:
/// - UIA-Aufrufe gehen per COM in die Zielanwendung und können hängen, wenn diese nicht reagiert.
///   Deshalb läuft jede Abfrage auf dem Threadpool mit hartem Timeout; im Zweifel kommt null zurück.
/// - Das UIA3Automation-Objekt wird auf einem MTA-Thread (Threadpool) erzeugt, nie auf dem UI-Thread,
///   damit Aufrufe nicht über den WPF-Dispatcher marshallt werden.
/// </summary>
public sealed class UiAutomationService : IDisposable
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(1500);

    /// <summary>Typen, die als "Ziel" eines Klicks sinnvoll sind. Innere Text-/Bildelemente werden zu diesen hochgereicht.</summary>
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
            // Zielanwendung antwortet nicht -> UIA bricht selbst ab, statt ewig zu blockieren.
            ConnectionTimeout = TimeSpan.FromMilliseconds(1000),
            TransactionTimeout = TimeSpan.FromMilliseconds(1000),
        };
        return automation;
    }

    /// <summary>Element unter einem Bildschirmpunkt (physische Pixel). null bei Fehler/Timeout.</summary>
    public Task<UiElementInfo?> GetElementAtAsync(int x, int y) => RunWithTimeout(() =>
    {
        var automation = _automation.Value;
        var element = automation.FromPoint(new System.Drawing.Point(x, y));
        if (element is null) return null;
        var target = FindMeaningfulAncestor(automation, element);

        var info = ToInfo(target);
        // Ziel hat keinen Namen, das ursprünglich getroffene (z. B. Text im Button) aber schon.
        if (string.IsNullOrWhiteSpace(info.Name) && !ReferenceEquals(target, element))
            info.Name = Clean(element.Properties.Name.ValueOrDefault);
        return info;
    });

    /// <summary>Aktuell fokussiertes Element (für Tastatureingaben und Passwortprüfung).</summary>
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

    /// <summary>Zeilenumbrüche entfernen und überlange Namen kürzen.</summary>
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
            Log.Info("UI-Automation-Abfrage: Zeitüberschreitung.");
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return null;
        }
        catch (Exception ex)
        {
            Log.Info($"UI-Automation-Abfrage fehlgeschlagen: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        if (_automation.IsValueCreated) _automation.Value.Dispose();
    }
}
