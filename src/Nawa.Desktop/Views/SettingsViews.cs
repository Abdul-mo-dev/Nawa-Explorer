using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

internal static class SettingsViews
{
    public static Control Create(SettingsSectionViewModel vm)
    {
        var view = vm switch
        {
            GeneralSettingsViewModel general => General(general), ModelSettingsViewModel models => Models(models),
            ConnectionSettingsViewModel connections => Connections(connections), MediaSettingsViewModel media => Media(media),
            KnowledgeSettingsViewModel knowledge => Knowledge(knowledge), IntegrationsSettingsViewModel integrations => Integrations(integrations),
            AboutSettingsViewModel about => About(about), _ => (Control)new Border()
        };
        view.DataContext = vm; return view;
    }
    private static Control General(GeneralSettingsViewModel vm)
    {
        var folder = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Width = 380 }; folder.Children.Add(NativeUi.Input("DefaultSaveFolder"));
        var browse = NativeUi.Action(vm.Text, "browse", vm.BrowseFolder); Grid.SetColumn(browse, 1); folder.Children.Add(browse);
        var agent = new Expander { Header = NativeUi.Key(vm.Text, "agentPreferences"), HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = NativeUi.Stack(NativeUi.Field(vm.Text, "systemInstructions", NativeUi.Input("AgentInstructions", true), "systemInstructionsHint"), NativeUi.Field(vm.Text, "maxToolRounds", NativeUi.Number("MaximumToolRounds", 1, 100))) };
        var display = NativeUi.Key(vm.Text, "appearance", "label"); display.Margin = new(0, 22, 0, 2);
        var chat = NativeUi.Key(vm.Text, "chatPreferences", "label"); chat.Margin = new(0, 24, 0, 2);
        var files = NativeUi.Key(vm.Text, "files", "label"); files.Margin = new(0, 24, 0, 2);
        var layout = NativeUi.Stack(Heading(vm, "general", "generalHint"), display,
            SettingRow(vm, "language", NativeUi.Options(vm.Text, "Language", ["en", "ja", "ar"], ["english", "japanese", "arabic"])),
            SettingRow(vm, "theme", NativeUi.Options(vm.Text, "Theme", ["system", "light", "dark"], ["system", "light", "dark"])),
            SettingRow(vm, "pattern", NativeUi.Options(vm.Text, "Pattern", ["arabesque", "floral", "lattice", "none"], ["arabesque", "floral", "lattice", "none"])), chat,
            SettingRow(vm, "chatFontSize", NativeUi.Number("FontSize", 10, 32)),
            SettingRow(vm, "defaultModel", NativeUi.Items("ChatModels", "DefaultModelId", "Name", true)), files,
            SettingRow(vm, "defaultSaveFolder", folder), agent, Protection(vm));
        layout.Spacing = 0; agent.Margin = new(0, 20, 0, 0); return NativeUi.Scroll(layout);
    }
    private static Control Protection(GeneralSettingsViewModel vm)
    {
        var diagnostics = new Expander { Header = NativeUi.Key(vm.Text, "mxcDiagnostics"), Content = NativeUi.Bound("MxcStatus", "muted"), HorizontalAlignment = HorizontalAlignment.Stretch };
        return NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "mxcTitle", "subtitle"), NativeUi.Check(vm.Text, "mxcEnable", "MxcEnabled"),
            NativeUi.Key(vm.Text, "mxcHint", "muted"),
            NativeUi.Field(vm.Text, "mxcNetwork", NativeUi.Options(vm.Text, "MxcNetworkAccess", ["none", "allowed"], ["mxcNetworkBlocked", "mxcNetworkAllowed"]), "mxcModelConnectionHint"),
            NativeUi.Key(vm.Text, "mxcPathsHint", "muted"),
            NativeUi.Field(vm.Text, "mxcReadFolders", NativeUi.Input("MxcReadOnlyPaths", true)), NativeUi.Action(vm.Text, "browse", vm.AddMxcReadFolder),
            NativeUi.Field(vm.Text, "mxcWriteFolders", NativeUi.Input("MxcReadWritePaths", true)), NativeUi.Action(vm.Text, "browse", vm.AddMxcWriteFolder),
            NativeUi.Field(vm.Text, "mxcDeniedFolders", NativeUi.Input("MxcDeniedPaths", true)), NativeUi.Action(vm.Text, "browse", vm.AddMxcDeniedFolder),
            Columns(NativeUi.Field(vm.Text, "mxcTimeout", NativeUi.Number("MxcMaxCommandSeconds", 1, 600)), NativeUi.Field(vm.Text, "mxcOutput", NativeUi.Number("MxcMaxOutputKiB", 4, 1024))),
            NativeUi.Key(vm.Text, "mxcLimits", "muted"),
            NativeUi.Wrap(NativeUi.Action(vm.Text, "mxcCheck", vm.CheckMxc), NativeUi.Action(vm.Text, "mxcProbe", vm.ProbeMxc)), diagnostics));
    }
    private static Control Models(ModelSettingsViewModel vm)
    {
        var cards = NativeUi.Repeater<ModelItem>("Models", item =>
        {
            var card = NativeUi.Card(NativeUi.Stack(NativeUi.Bound("Name", "label"), NativeUi.Bound("Model", "muted"), NativeUi.Bound("Protocol", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, "edit", vm.EditModel, item), NativeUi.Action(vm.Text, "testConnection", vm.TestModel, item)), NativeUi.Wrap(NativeUi.Action(vm.Text, "start", vm.StartLocal, item), NativeUi.Action(vm.Text, "stop", vm.StopLocal, item), NativeUi.Action(vm.Text, "logs", vm.ViewLogs, item)), NativeUi.Action(vm.Text, "delete", vm.DeleteModel, item, css: "quiet"))); card.Margin = new(0, 0, 0, 10); return card;
        });
        var list = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 14 }; list.Children.Add(NativeUi.Action(vm.Text, "addModel", vm.AddModel, css: "primary", icon: "plus")); var scrollList = NativeUi.Scroll(cards); Grid.SetRow(scrollList, 1); list.Children.Add(scrollList);
        var advanced = new Expander { Header = NativeUi.Key(vm.Text, "reasoningSettings"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(NativeUi.Check(vm.Text, "omitTemperature", "OmitTemperature"), NativeUi.Field(vm.Text, "reasoningEffort", NativeUi.Choices("ReasoningEffort", vm.ReasoningOptions)), NativeUi.Field(vm.Text, "thinkingBudget", NativeUi.Number("ThinkingBudgetTokens", 0, 1000000)), NativeUi.Field(vm.Text, "embeddingRevision", NativeUi.Input("EmbeddingRevision"))) };
        var local = new Expander { Header = NativeUi.Key(vm.Text, "localRuntime"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = NativeUi.Stack(NativeUi.Field(vm.Text, "executable", NativeUi.Input("LocalExecutable")), NativeUi.Action(vm.Text, "browse", vm.BrowseExecutable), NativeUi.Field(vm.Text, "arguments", NativeUi.Input("LocalArguments", true), "oneArgumentPerLine")) };
        var geminiConfirmation = NativeUi.Check(vm.Text, "geminiInteractionsConfirm", "CopilotGeminiInteractionsConfirmed"); geminiConfirmation.Name = "NawaGeminiInteractions";
        var gemini = NativeUi.Stack(NativeUi.Key(vm.Text, "geminiInteractionsHint", "muted"), geminiConfirmation); NativeUi.Visible(gemini, "IsGemini");
        var form = NativeUi.Card(NativeUi.Stack(
            NativeUi.Key(vm.Text, "modelConfiguration", "subtitle"),
            NativeUi.Field(vm.Text, "name", NativeUi.Input("Name")),
            Columns(NativeUi.Field(vm.Text, "apiProtocol", NativeUi.Choices("Protocol", vm.Protocols)), NativeUi.Field(vm.Text, "modelId", NativeUi.Input("Model"))),
            NativeUi.Field(vm.Text, "baseUrl", NativeUi.Input("BaseUrl")), NativeUi.Field(vm.Text, "apiKey", NativeUi.Input("ApiKey", secret: true), "apiKeyHint"), gemini,
            NativeUi.Check(vm.Text, "enabled", "Enabled"),
            NativeUi.Wrap(NativeUi.Check(vm.Text, "chatCapability", "CanChat"), NativeUi.Check(vm.Text, "toolCapability", "CanUseTools"), NativeUi.Check(vm.Text, "visionCapability", "CanSeeImages"), NativeUi.Check(vm.Text, "embeddingCapability", "CanEmbed"), NativeUi.Check(vm.Text, "imageGeneration", "CanGenerateImages")),
            Columns(NativeUi.Field(vm.Text, "temperature", NativeUi.Number("Temperature", 0, 2, .1m)), NativeUi.Field(vm.Text, "maxOutputTokens", NativeUi.Number("MaximumOutputTokens", 1, 1000000))),
            NativeUi.Field(vm.Text, "contextWindow", NativeUi.Number("ContextWindow", 128, 10000000)), NativeUi.Field(vm.Text, "embeddingModel", NativeUi.Input("EmbeddingModel")), advanced, local)); NativeUi.Visible(form, "IsEditing");
        var right = NativeUi.Stack(form, NativeUi.Key(vm.Text, "selectModelToEdit", "muted"), NativeUi.Bound("Status", "muted"));
        return new TabControl { Name = "NawaModelSettingsTabs", Items = {
            new TabItem { Header = NativeUi.Key(vm.Text, "localModels"), Content = new LocalModelsView(vm.LocalManager) },
            new TabItem { Header = NativeUi.Key(vm.Text, "remoteModels"), Content = TwoPanels(list, NativeUi.Scroll(right), 270) }
        }};
    }
    private static Control Connections(ConnectionSettingsViewModel vm)
    {
        var registrations = NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "applicationRegistration", "subtitle"), NativeUi.Key(vm.Text, "oauthSetupHint", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, "google", vm.Configure, "google"), NativeUi.Action(vm.Text, "microsoft", vm.Configure, "microsoft"))));
        var form = NativeUi.Card(NativeUi.Stack(NativeUi.Bound("EditingProvider", "label"), NativeUi.Field(vm.Text, "clientId", NativeUi.Input("ClientId")), NativeUi.Field(vm.Text, "tenant", NativeUi.Input("Tenant")), NativeUi.Field(vm.Text, "clientSecret", NativeUi.Input("ClientSecret", secret: true), "apiKeyHint"))); NativeUi.Visible(form, "IsEditing");
        var services = NativeUi.Repeater<SelectableService>("Services", service =>
        {
            var selected = new CheckBox { Content = service.Name }; selected.Bind(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("Selected") { Mode = BindingMode.TwoWay });
            return NativeUi.Wrap(selected, NativeUi.Options(vm.Text, "Access", ["read", "read-write"], ["readOnly", "readWrite"]));
        });
        var connect = NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "connectAccount", "subtitle"), NativeUi.Choices("ConnectProvider", vm.Providers), services, NativeUi.Wrap(NativeUi.Action(vm.Text, "connect", vm.Connect, css: "primary"), NativeUi.Action(vm.Text, "cancel", vm.CancelConnect)), NativeUi.Bound("Status", "muted")));
        var accounts = NativeUi.Repeater<AccountItem>("Accounts", item =>
        {
            var card = NativeUi.Card(NativeUi.Stack(NativeUi.Bound("AccountLabel", "label"), NativeUi.Bound("Provider", "muted"), NativeUi.Bound("Status"), NativeUi.Bound("AccessSummary"), NativeUi.Bound("LastError"), NativeUi.Wrap(NativeUi.Action(vm.Text, "reconnect", vm.Reconnect, item), NativeUi.Action(vm.Text, "disconnect", vm.Disconnect, item)))); card.Margin = new(0, 0, 0, 10); return card;
        });
        return NativeUi.Scroll(NativeUi.Stack(registrations, form, connect, NativeUi.Key(vm.Text, "connectedAccounts", "subtitle"), accounts));
    }
    private static Control Media(MediaSettingsViewModel vm) => NativeUi.Scroll(NativeUi.Card(NativeUi.Stack(Heading(vm, "media", "mediaSettingsHint"), NativeUi.Field(vm.Text, "imageGeneration", NativeUi.Items("Models", "ModelId", "Name", true), "imageEndpointHint"), NativeUi.Key(vm.Text, "mediaCompatibilityHint", "muted"), NativeUi.Key(vm.Text, "mediaSearch", "subtitle"), new TextBlock { Text = "Openverse" }, NativeUi.Key(vm.Text, "openverseHint", "muted"))));
    private static Control Knowledge(KnowledgeSettingsViewModel vm)
    {
        var native = NativeUi.Stack(NativeUi.Field(vm.Text, "embeddingModel", NativeUi.Items("Models", "ModelId", "Name", true), "embeddingHint"), NativeUi.Action(vm.Text, "keywordOnly", new Nawa.Presentation.Infrastructure.RelayCommand(() => vm.ModelId = "")), Columns(NativeUi.Field(vm.Text, "chunkSize", NativeUi.Number("ChunkSize", 200, 16000)), NativeUi.Field(vm.Text, "chunkOverlap", NativeUi.Number("ChunkOverlap", 0, 15999))), NativeUi.Field(vm.Text, "knowledgeOcrLanguage", NativeUi.Input("OcrLanguage"), "knowledgeOcrHint")); NativeUi.Visible(native, "IsNative");
        var remote = NativeUi.Stack(NativeUi.Field(vm.Text, "knowledgeServerUrl", NativeUi.Input("ServerUrl")), NativeUi.Check(vm.Text, "knowledgeAllowRemote", "AllowRemote"), NativeUi.Key(vm.Text, "knowledgeRemoteHint", "muted"), NativeUi.Field(vm.Text, "knowledgeServiceKey", NativeUi.Input("ApiKey", secret: true), "knowledgeKeyHint"), NativeUi.Bound("KeyStatus", "muted"), NativeUi.Check(vm.Text, "knowledgeClearKey", "ClearKey"), NativeUi.Field(vm.Text, "knowledgeTimeout", NativeUi.Number("TimeoutSeconds", 5, 300)), NativeUi.Action(vm.Text, "knowledgeSaveAndTest", vm.TestConnection), NativeUi.Bound("ConnectionStatus", "muted")); NativeUi.Visible(remote, "IsMyAgent");
        return NativeUi.Scroll(NativeUi.Card(NativeUi.Stack(Heading(vm, "knowledge", "knowledgeBackendHint"), NativeUi.Field(vm.Text, "knowledgeBackend", NativeUi.Options(vm.Text, "Backend", ["native", "myagent"], ["knowledgeNative", "knowledgeMyAgent"])), native, remote, NativeUi.Field(vm.Text, "retrievalLimit", NativeUi.Number("RetrievalLimit", 1, 50)), NativeUi.Key(vm.Text, "reindexAfterChanges", "muted"))));
    }

    private static Control Integrations(IntegrationsSettingsViewModel vm)
    {
        var servers = NativeUi.Repeater<McpServerItem>("Servers", server =>
        {
            var card = NativeUi.Card(NativeUi.Stack(NativeUi.Bound("Name", "label"), NativeUi.Bound("Transport", "muted"), NativeUi.Bound("Command", "muted"), NativeUi.Bound("Url", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, "edit", vm.EditServer, server), NativeUi.Action(vm.Text, "discoverTools", vm.TestServer, server), NativeUi.Action(vm.Text, "delete", vm.DeleteServer, server)))); card.Margin = new(0, 0, 0, 10); return card;
        });
        var editor = NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "serverConfiguration", "subtitle"), NativeUi.Field(vm.Text, "name", NativeUi.Input("Name")), NativeUi.Field(vm.Text, "transport", NativeUi.Choices("Transport", vm.Transports)), NativeUi.Field(vm.Text, "command", NativeUi.Input("CommandLine")), NativeUi.Field(vm.Text, "arguments", NativeUi.Input("Arguments", true), "oneArgumentPerLine"), NativeUi.Field(vm.Text, "serverUrl", NativeUi.Input("Url")), NativeUi.Field(vm.Text, "bearerToken", NativeUi.Input("BearerToken", secret: true), "apiKeyHint"), NativeUi.Field(vm.Text, "environmentVariables", NativeUi.Input("EnvironmentVariables", true), "environmentHint"), NativeUi.Check(vm.Text, "clearEnvironment", "ClearEnvironment"), NativeUi.Check(vm.Text, "enabled", "Enabled"))); NativeUi.Visible(editor, "IsEditing");
        var skillRows = NativeUi.Repeater<SkillItem>("Skills", item =>
        {
            var card = NativeUi.Card(NativeUi.Stack(NativeUi.Bound("Name", "label"), NativeUi.Bound("Description", "muted"), NativeUi.Bound("Path", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, item.Enabled ? "disable" : "enable", vm.ToggleSkill, item), NativeUi.Action(vm.Text, "remove", vm.RemoveSkill, item)))); card.Margin = new(0, 0, 0, 10); return card;
        });
        var skills = NativeUi.Stack(NativeUi.Key(vm.Text, "skills", "subtitle"), NativeUi.Key(vm.Text, "skillsHint", "muted"), NativeUi.Field(vm.Text, "skillPath", NativeUi.Input("SkillPath")), NativeUi.Wrap(NativeUi.Action(vm.Text, "browse", vm.BrowseSkill), NativeUi.Action(vm.Text, "addSkill", vm.AddSkill, css: "primary")), skillRows);
        return NativeUi.Scroll(NativeUi.Stack(NativeUi.Key(vm.Text, "mcpServers", "subtitle"), NativeUi.Action(vm.Text, "addServer", vm.AddServer, css: "primary", icon: "plus"), servers, editor, NativeUi.Bound("Status", "muted"), new Separator(), skills));
    }
    private static Control About(AboutSettingsViewModel vm)
    {
        var diagnostics = new SelectableTextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontFamily = Avalonia.Media.FontFamily.Parse("Cascadia Code,Consolas,monospace"), FontSize = 12 }; diagnostics.Bind(TextBlock.TextProperty, new Binding("Diagnostics"));
        var details = new Expander { Header = NativeUi.Key(vm.Text, "diagnostics"), Content = diagnostics, HorizontalAlignment = HorizontalAlignment.Stretch };
        var migration = NativeUi.Card(NativeUi.Stack(NativeUi.Key(vm.Text, "migrationTitle", "subtitle"), NativeUi.Key(vm.Text, "migrationHint", "muted"), NativeUi.Field(vm.Text, "legacyProfilePath", NativeUi.Input("MigrationPath")), NativeUi.Wrap(NativeUi.Action(vm.Text, "browse", vm.BrowseProfile), NativeUi.Action(vm.Text, "previewImport", vm.PreviewImport)), NativeUi.Bound("ImportPreview"), NativeUi.Action(vm.Text, "importNow", vm.Import), NativeUi.Bound("ImportResult")));
        return NativeUi.Scroll(NativeUi.Stack(NativeUi.Key(vm.Text, "about", "subtitle"), NativeUi.Key(vm.Text, "standaloneDescription", "muted"), NativeUi.Wrap(NativeUi.Action(vm.Text, "openDataFolder", vm.RevealData), NativeUi.Action(vm.Text, "copyDiagnostics", vm.CopyDiagnostics)), details, migration));
    }
    private static Control Heading(SettingsSectionViewModel vm, string title, string hint) => NativeUi.Stack(NativeUi.Key(vm.Text, title, "subtitle"), NativeUi.Key(vm.Text, hint, "muted"));
    private static Control SettingRow(SettingsSectionViewModel vm, string label, Control value)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 24, MinHeight = 52 };
        grid.Children.Add(NativeUi.Key(vm.Text, label)); value.HorizontalAlignment = HorizontalAlignment.Right; value.VerticalAlignment = VerticalAlignment.Center;
        if (value is ComboBox) { value.Width = 250; value.Classes.Add("settings-value"); }
        if (value is NumericUpDown) value.Width = 130;
        value.Bind(Avalonia.Automation.AutomationProperties.NameProperty, NativeUi.Localize(vm.Text, label)); Grid.SetColumn(value, 1); grid.Children.Add(value);
        var border = new Border { Child = grid, BorderThickness = new(0, 0, 0, 1) }; border.Bind(Border.BorderBrushProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NawaSubtleBorder")); return border;
    }
    private static Grid Columns(Control left, Control right)
    { var grid = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 18 }; grid.Children.Add(left); Grid.SetColumn(right, 1); grid.Children.Add(right); return grid; }
    private static Grid TwoPanels(Control left, Control right, double width)
    { var grid = new Grid { ColumnDefinitions = new($"{width},*"), ColumnSpacing = 20 }; grid.Children.Add(left); Grid.SetColumn(right, 1); grid.Children.Add(right); return grid; }
}
