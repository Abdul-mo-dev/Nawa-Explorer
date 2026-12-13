using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Smoke;

internal static class ModelSettingsSmoke
{
    public static async Task CheckAsync(ShellViewModel shell, Window window, string output, Action<bool, string> check, Func<Task> flush)
    {
        await shell.OpenSettingsAsync("models"); await flush();
        var models = shell.Settings.Models;
        var outer = Named<TabControl>(window, "NawaModelSettingsTabs");
        var local = Named<TabControl>(window, "NawaLocalModelTabs");
        check(local.Items.Count == 3, "Local manager exposes Profiles, Models and Binaries tabs");
        Click(window, (TabItem)local.Items[1]!); await flush();
        check(local.SelectedIndex == 1 && Named<TextBlock>(window, "NawaRecommendedLocalModel").Text == models.LocalManager.RecommendedName,
            "Models tab displays the real recommended model label");
        check(window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == models.LocalManager.RecommendedFile), "Recommended GGUF filename is visible");
        Capture(window, output, "02-local-model-files");
        Click(window, (TabItem)local.Items[2]!); await flush();
        check(local.SelectedIndex == 2 && window.GetVisualDescendants().OfType<Button>().Any(button => ReferenceEquals(button.Command, models.LocalManager.LoadReleases)),
            "Binaries tab exposes release discovery");
        Click(window, (TabItem)local.Items[0]!); await flush();
        Click(window, window.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.Command, models.LocalManager.AddProfile))); await flush();
        var profileName = Named<TextBox>(window, "NawaLocalProfileName"); profileName.BringIntoView(); await flush();
        profileName.Focus(); profileName.SelectAll(); window.KeyTextInput("Native retained profile draft"); await flush();
        check(models.LocalManager.Name == "Native retained profile draft" && models.HasUnsavedChanges, "Local profile editing updates the dirty state through native text input");
        await shell.NavigateAsync("agent"); await shell.OpenSettingsAsync("models"); await flush();
        check(models.LocalManager.Name == "Native retained profile draft" && Named<TextBox>(window, "NawaLocalProfileName").Text == models.LocalManager.Name,
            "Leaving Settings and returning preserves the local profile draft");
        await models.LocalManager.DiscardAsync(); await flush();
        Click(window, (TabItem)outer.Items[1]!); await flush();
        Click(window, window.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.Command, models.AddModel))); await flush();
        var protocol = window.GetVisualDescendants().OfType<ComboBox>().Single(control => ReferenceEquals(control.ItemsSource, models.Protocols));
        protocol.SelectedItem = "gemini"; await flush();
        var confirmation = Named<CheckBox>(window, "NawaGeminiInteractions"); confirmation.BringIntoView(); await flush();
        check(models.IsGemini && confirmation.IsEffectivelyVisible, "Gemini protocol reveals the Interactions compatibility option");
        Click(window, confirmation); await flush();
        check(models.CopilotGeminiInteractionsConfirmed, "Gemini Interactions checkbox changes the real saved-model option");
        Capture(window, output, "02-gemini-interactions");
        protocol.SelectedItem = "openai"; await flush();
        check(!confirmation.IsEffectivelyVisible, "Gemini-specific option hides for another protocol");
        await models.DiscardAsync(); outer.SelectedIndex = 0; await flush();
    }
    public static void CheckLabels(ShellViewModel shell, Window window, Action<bool, string> check)
    {
        var local = Named<TabControl>(window, "NawaLocalModelTabs");
        var keys = new[] { "localProfiles", "localModelFiles", "localBinaries" };
        check(local.Items.Cast<TabItem>().Select((tab, index) => tab.Header is TextBlock label && label.Text == shell.Text[keys[index]]).All(value => value),
            $"Local model tabs update to {shell.Text.Language} without rebuilding drafts");
    }
    private static T Named<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void Click(Window window, Control control)
    {
        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) throw new InvalidOperationException("Unavailable native model settings control: " + control.Name);
        var point = control.TranslatePoint(new Point(Math.Min(80, control.Bounds.Width / 2), control.Bounds.Height / 2), window) ?? throw new InvalidOperationException("Detached model settings control");
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
    }
    private static void Capture(Window window, string output, string name)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing model settings frame");
        frame.Save(Path.Combine(output, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}
