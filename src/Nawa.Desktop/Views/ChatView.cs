using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nawa.Desktop.Controls;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.Models;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

/// <summary>The shared Nawa conversation surface, rendered entirely with native controls.</summary>
public sealed class ChatView : UserControl, IDisposable
{
    private readonly ChatSessionViewModel _vm;
    private readonly ShellViewModel _shell;
    private readonly bool _sidebar;
    private readonly Border _readingColumn;
    private readonly Button _jumpLatest;
    private readonly StackPanel _transcript = new() { Spacing = 24 };
    private readonly Dictionary<ChatMessageViewModel, Control> _messageViews = [];
    private readonly Dictionary<string, Expander> _historyActivities = [];
    private readonly ScrollViewer _scroll;
    private readonly Control _pattern;
    private readonly Border _patternSpace;
    private readonly Border _welcome;
    private readonly Expander _activity;
    private readonly ActivityGlyph _activityGlyph = new();
    private readonly TextBlock _activityLabel = new() { FontSize = 12 };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _workspaceLabel = new() { FontSize = 12, MaxWidth = 108, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _shortcut = new() { FontSize = 11 };
    private readonly TextBlock _outcome = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new(8, 0) };
    private readonly ComboBox _model;
    private readonly ComboBox _modes;
    private readonly Grid _footer;
    private readonly ScrollViewer _footerScroll;
    private bool _followTail = true, _scrollPending, _refreshPending, _autoScrolling, _disposed;

    public ChatView(ChatSessionViewModel vm, ShellViewModel shell, bool sidebar = false)
    {
        _vm = vm; _shell = shell; _sidebar = sidebar; DataContext = vm;
        var layout = new Grid { RowDefinitions = new("58,*,Auto"), ClipToBounds = true };
        var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16, Margin = new(sidebar ? 12 : 22, 8) };
        header.Children.Add(_title);
        var newChat = IconButton("newChat", "new-chat", new RelayCommand(() => shell.NewConversationFor(vm)));
        var options = IconButton("conversationOptions", "more");
        var optionsPanel = NativeUi.Stack(NativeUi.Action(vm.Text, "copy", vm.CopyConversation, css: "quiet", icon: "copy"), NativeUi.Action(vm.Text, "exportHistory", vm.ExportConversation, css: "quiet", icon: "download"));
        optionsPanel.Spacing = 3; optionsPanel.MinWidth = 190;
        options.Flyout = new Flyout { Content = optionsPanel, Placement = PlacementMode.Bottom };
        options.Bind(IsVisibleProperty, CountVisibility("Messages.Count"));
        var actions = NativeUi.Row(newChat, options); if (sidebar) actions.Children.Add(IconButton("hideChatSidebar", "close", shell.HideChatSidebar)); actions.Spacing = 3; Grid.SetColumn(actions, 1); header.Children.Add(actions);
        var headerBorder = new Border { Child = header }; headerBorder.Classes.Add("chat-header"); layout.Children.Add(headerBorder);

        _activity = CreateActivity();
        _readingColumn = new Border { MaxWidth = 864, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new(sidebar ? 16 : 32, 24, sidebar ? 16 : 32, 32), Child = _transcript };
        _scroll = NativeUi.Scroll(_readingColumn);
        _scroll.ScrollChanged += ScrollChanged;
        _transcript.LayoutUpdated += TranscriptLayoutUpdated;
        var conversation = new Grid { ClipToBounds = true };
        var pattern = NativeUi.Pattern("arabesque", .14);
        _pattern = pattern;
        pattern.Bind(NawaPattern.PatternProperty, new Binding("Pattern") { Source = shell });
        pattern.HorizontalAlignment = HorizontalAlignment.Right; pattern.VerticalAlignment = VerticalAlignment.Bottom;
        pattern.Name = "NawaChatPattern"; pattern.Width = 340; pattern.Height = 340; pattern.IsHitTestVisible = false; pattern.Margin = new(0, 0, -105, -110);
        _patternSpace = new Border
        {
            Name = "NawaChatPatternSpace", Child = pattern, Width = 300, Height = 220,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false, ClipToBounds = true,
            OpacityMask = new RadialGradientBrush
            {
                Center = new(1, 1, RelativeUnit.Relative), GradientOrigin = new(1, 1, RelativeUnit.Relative),
                RadiusX = new(1, RelativeUnit.Relative), RadiusY = new(1, RelativeUnit.Relative),
                GradientStops = [new(Colors.Black, .2), new(Colors.Transparent, 1)]
            }
        };
        // The ornament has its own clipped remainder, above the scroll surface
        // but outside all message content. ScrollViewer.Extent is at least the
        // viewport height, so it cannot measure the available blank space.
        conversation.Children.Add(_scroll); conversation.Children.Add(_patternSpace);
        _jumpLatest = new Button { Content = NativeUi.Row(NativeUi.Icon("chevron-down", 14), NativeUi.Key(vm.Text, "jumpToLatest")), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(8), Padding = new(12, 7), IsVisible = false };
        _jumpLatest.Classes.Add("chat-attachment"); _jumpLatest.Click += (_, _) => { _followTail = true; _jumpLatest.IsVisible = false; FollowTail(); }; conversation.Children.Add(_jumpLatest);
        var mark = NativeUi.BrandMark(44); mark.HorizontalAlignment = HorizontalAlignment.Center;
        var welcomeTitle = NativeUi.Key(vm.Text, "chatWelcomeTitle", "chat-empty-title"); welcomeTitle.TextAlignment = TextAlignment.Center;
        var welcomeHint = NativeUi.Key(vm.Text, "chatWelcomeHint", "chat-empty-hint"); welcomeHint.TextAlignment = TextAlignment.Center; welcomeHint.MaxWidth = 430;
        var greeting = NativeUi.Stack(mark, welcomeTitle, welcomeHint); greeting.Spacing = 12;
        _welcome = new Border { Child = greeting, MaxWidth = 480, Padding = new(20, 24), Margin = new(24, 0, 24, 40), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        conversation.Children.Add(_welcome); Grid.SetRow(conversation, 1); layout.Children.Add(conversation);

        var footerContent = new StackPanel { Spacing = 8 };
        var approvals = NativeUi.Repeater<ApprovalViewModel>("Approvals", approval =>
        {
            var arguments = new SelectableTextBlock { Text = approval.Arguments, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var summary = NativeUi.Row(NativeUi.Icon("warning", 16), NativeUi.Key(vm.Text, "approvalRequired", "label"));
            var body = NativeUi.Stack(summary, NativeUi.Bound("Tool"), new ScrollViewer { Content = arguments, MaxHeight = 120 }, NativeUi.Row(NativeUi.Action(vm.Text, "approve", approval.Approve, css: "primary"), NativeUi.Action(vm.Text, "deny", approval.Decline)));
            body.Spacing = 8; var box = new Border { Child = body, Margin = new(0, 0, 0, 6) }; box.Classes.Add("approval"); return box;
        }); approvals.Bind(IsVisibleProperty, CountVisibility("Approvals.Count")); footerContent.Children.Add(approvals);
        var error = new Border { Child = NativeUi.Bound("Error") }; error.Classes.Add("error"); error.Bind(IsVisibleProperty, new Binding("Error") { Converter = new FuncValueConverter<string, bool>(value => !string.IsNullOrWhiteSpace(value)) }); footerContent.Children.Add(error);
        var retrySave = NativeUi.Action(vm.Text, "retrySave", vm.RetryPersistence); NativeUi.Visible(retrySave, "HasPendingSave"); footerContent.Children.Add(retrySave);
        var draftError = NativeUi.Stack(NativeUi.Key(vm.Text, "draftSaveFailed", "muted"), NativeUi.Bound("DraftSaveError", "muted"), NativeUi.Action(vm.Text, "retryDraftSave", vm.RetryDraftSave, css: "quiet"));
        draftError.Bind(IsVisibleProperty, new Binding("DraftSaveError") { Converter = new FuncValueConverter<string, bool>(value => !string.IsNullOrWhiteSpace(value)) }); footerContent.Children.Add(draftError);

        var toolbar = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        _modes = NativeUi.Options(vm.Text, "Mode", ["agent", "workspace"], ["agentMode", "workspaceMode"]);
        _modes.ItemTemplate = new FuncDataTemplate<object>((_, _) => ComposerChoiceLabel());
        _modes.Name = "NawaChatModePicker"; _modes.Classes.Add("composer-select"); _modes.MinWidth = 112; _modes.MaxWidth = 190; _modes.IsVisible = vm.Mode != "file";
        // A mode is an independent conversation, not a mutable label on history.
        _modes.Bind(SelectingItemsControl.SelectedValueProperty, new Binding("Mode") { Mode = BindingMode.OneWay });
        _modes.SelectionChanged += (_, _) =>
        {
            if (_modes.SelectedValue is not string requested || requested == vm.Mode || vm.Mode == "file") return;
            shell.SwitchChatMode(requested, vm);
            _modes.SetCurrentValue(SelectingItemsControl.SelectedValueProperty, vm.Mode);
        };
        _modes.Bind(AutomationProperties.NameProperty, NativeUi.Localize(vm.Text, "mode"));
        var workspaces = NativeUi.Items("Workspaces", "WorkspaceId", "Name", true); workspaces.MinWidth = 230; workspaces.MaxWidth = 340;
        var workspaceButton = new Button { Content = NativeUi.Row(NativeUi.Icon("folder", 14), _workspaceLabel), Padding = new(5, 3), MinHeight = 30 };
        workspaceButton.Classes.Add("quiet"); workspaceButton.Classes.Add("composer-context");
        workspaceButton.Bind(AutomationProperties.NameProperty, NativeUi.Localize(vm.Text, "workspace"));
        workspaceButton.Flyout = new Flyout { Content = NativeUi.Stack(NativeUi.Key(vm.Text, "workingDirectory", "label"), workspaces, NativeUi.Bound("ContextPath", "muted"), NativeUi.Action(vm.Text, "useCurrentFolder", vm.UseOpenedFolder, css: "quiet", icon: "folder")), Placement = PlacementMode.Top };
        workspaceButton.Bind(IsVisibleProperty, new Binding("Mode") { Converter = new FuncValueConverter<string, bool>(value => value != "file") });
        ToolTip.SetTip(workspaceButton, NativeUi.Key(vm.Text, "workspace"));
        var scope = NativeUi.Row(_modes, workspaceButton); scope.Spacing = 3;
        var fileScope = NativeUi.Row(NativeUi.Icon("file", 14), NativeUi.Key(vm.Text, "fileChat", "muted")); fileScope.IsVisible = vm.Mode == "file"; scope.Children.Add(fileScope);
        toolbar.Children.Add(scope);
        var modelArea = new Grid();
        _model = NativeUi.Items("Models", "ModelId", "Name", true); _model.Name = "NawaChatModelPicker"; _model.Classes.Add("composer-select"); _model.MinWidth = 110; _model.MaxWidth = 240; _model.HorizontalAlignment = HorizontalAlignment.Right;
        _model.ItemTemplate = new FuncDataTemplate<object>((_, _) => ComposerChoiceLabel());
        _model.Bind(ToolTip.TipProperty, new Binding("SelectedItem.Name") { Source = _model });
        _model.Bind(AutomationProperties.NameProperty, NativeUi.Localize(vm.Text, "model")); _model.Bind(IsVisibleProperty, CountVisibility("Models.Count"));
        var addModel = NativeUi.Action(vm.Text, "chooseModel", shell.OpenSettings, "models", css: "quiet"); addModel.MinHeight = 30; addModel.Padding = new(8, 3); addModel.FontSize = 12;
        addModel.Bind(IsVisibleProperty, CountVisibility("Models.Count", inverse: true));
        modelArea.Children.Add(_model); modelArea.Children.Add(addModel); Grid.SetColumn(modelArea, 1); toolbar.Children.Add(modelArea);
        footerContent.Children.Add(toolbar);
        var sourceContext = NativeUi.Bound("ContextPath", "muted"); sourceContext.FontSize = 11; sourceContext.TextWrapping = TextWrapping.NoWrap; sourceContext.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(sourceContext, NativeUi.Bound("ContextPath")); footerContent.Children.Add(sourceContext);
        var selectionPreview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 130 };
        selectionPreview.Bind(TextBlock.TextProperty, new Binding("SelectionPreview"));
        var selectionHint = new TextBlock { Text = vm.Text.Language switch { "ja" => "この選択範囲と今回のメッセージのみを送信します。文書全体と以前の会話は含みません。", "ar" => "سيُرسل هذا التحديد ورسالتك الحالية فقط. لن يُضمّن باقي المستند أو سجل المحادثة.", _ => "Sends this selection and your current message only. The rest of the document and earlier conversation are excluded." }, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        var selectedContext = new Expander { Header = NativeUi.Bound("SelectionSummary"), Content = NativeUi.Stack(selectionHint, new ScrollViewer { Content = selectionPreview, MaxHeight = 150 }), HorizontalAlignment = HorizontalAlignment.Stretch };
        NativeUi.Visible(selectedContext, "IsSelectionOnly"); footerContent.Children.Add(selectedContext);

        var attachmentItems = NativeUi.Repeater<string>("Attachments", path =>
        {
            var label = new TextBlock { Text = Path.GetFileName(path), MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var close = IconButton("remove", "close", vm.RemoveAttachment, path); close.Width = 24; close.Height = 24; close.Padding = new(5);
            var chip = new Border { Child = NativeUi.Row(NativeUi.Icon("paperclip", 13), label, close), Padding = new(9, 3, 3, 3), CornerRadius = new(8), Margin = new(0, 0, 6, 4) };
            chip.Classes.Add("chat-attachment"); ToolTip.SetTip(chip, path); return chip;
        });
        attachmentItems.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        var attachmentsScroll = NativeUi.Scroll(attachmentItems); attachmentsScroll.Name = "NawaChatSources"; attachmentsScroll.MaxHeight = 90; attachmentsScroll.Bind(IsVisibleProperty, CountVisibility("Attachments.Count")); footerContent.Children.Add(attachmentsScroll);

        var input = NativeUi.Input("Draft", true); input.Name = "NawaMessageInput"; input.Classes.Add("composer-input"); input.MinHeight = 38; input.MaxHeight = 168; input.Padding = new(3, 7); input.FontSize = 14;
        input.Bind(AutomationProperties.NameProperty, NativeUi.Localize(vm.Text, "composerPlaceholder")); NativeUi.Placeholder(input, vm.Text, "composerPlaceholder");
        ToolTip.SetTip(input, _shortcut);
        input.AddHandler(KeyDownEvent, (_, e) =>
        {
            // The IME owns Enter while composing Japanese/other preedit text.
            if (input.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText))) return;
            if (e.Key == Key.Enter && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Control))
            { if (vm.Send.CanExecute(null)) vm.Send.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape && vm.Stop.CanExecute(null)) { vm.Stop.Execute(null); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        var attach = IconButton("attach", "plus", vm.AttachFiles); attach.HorizontalAlignment = HorizontalAlignment.Left; NativeUi.Visible(attach, "IsSelectionOnly", true);
        var send = IconButton("send", "up", vm.Send); send.Classes.Add("chat-send");
        var stop = IconButton("stop", "stop", vm.Stop); stop.Classes.Add("chat-send"); NativeUi.Visible(stop, "IsRunning"); NativeUi.Visible(send, "IsRunning", true);
        var sendArea = new Grid { HorizontalAlignment = HorizontalAlignment.Right }; sendArea.Children.Add(send); sendArea.Children.Add(stop);
        var taskOptions = CreateTaskOptionsButton(); NativeUi.Visible(taskOptions, "IsSelectionOnly", true);
        var inputActions = new Grid { ColumnDefinitions = new("*,Auto") }; inputActions.Children.Add(NativeUi.Row(attach, taskOptions)); Grid.SetColumn(sendArea, 1); inputActions.Children.Add(sendArea);
        var inputBody = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 6 }; inputBody.Children.Add(input); Grid.SetRow(inputActions, 1); inputBody.Children.Add(inputActions);
        var composer = new Border { Name = "NawaChatComposer", Child = inputBody, Padding = new(13, 8), MinHeight = 112, CornerRadius = new(25) }; composer.Classes.Add("chat-composer"); footerContent.Children.Add(composer);
        _outcome.Classes.Add("muted"); footerContent.Children.Add(_outcome);
        var modelHint = NativeUi.Key(vm.Text, "noModel", "muted"); modelHint.FontSize = 12; modelHint.HorizontalAlignment = HorizontalAlignment.Center; modelHint.TextAlignment = TextAlignment.Center;
        modelHint.Bind(IsVisibleProperty, CountVisibility("Models.Count", inverse: true)); footerContent.Children.Add(modelHint);
        _footer = new Grid { MaxWidth = 800, Margin = new(32, 4, 32, 16), HorizontalAlignment = HorizontalAlignment.Stretch };
        _footer.Children.Add(footerContent); _footerScroll = NativeUi.Scroll(_footer); Grid.SetRow(_footerScroll, 2); layout.Children.Add(_footerScroll);
        Content = layout;
        vm.Messages.CollectionChanged += MessagesChanged; vm.Activity.CollectionChanged += ActivityChanged; vm.CurrentArtifacts.CollectionChanged += ActivityChanged; vm.Workspaces.CollectionChanged += WorkspacesChanged;
        vm.PropertyChanged += SessionChanged; vm.Text.Changed += LanguageChanged;
        AttachedToVisualTree += async (_, _) => { try { await vm.EnsureRestoredHistoryAsync(); } catch (Exception error) { shell.ShowError(error); } FollowTail(); };
        SizeChanged += (_, _) => UpdateSize();
        RefreshTranscript(); UpdateSession(); UpdateSize();
    }

    private Expander CreateActivity()
    {
        var details = NativeUi.Repeater<ToolActivityViewModel>("Activity", ActivityStep);
        var files = NativeUi.Repeater<AgentArtifactItem>("CurrentArtifacts", ArtifactCard);
        var outputHeading = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 }; outputHeading.Children.Add(NativeUi.Key(_vm.Text, "agentOutputs", "label"));
        var refresh = IconButton("agentRefreshOutputs", "refresh", _vm.RefreshArtifacts); Grid.SetColumn(refresh, 1); outputHeading.Children.Add(refresh);
        var outputSection = NativeUi.Stack(outputHeading, NativeUi.Key(_vm.Text, "agentOutputHint", "muted"), files); outputSection.Spacing = 7; outputSection.Bind(IsVisibleProperty, CountVisibility("CurrentArtifacts.Count"));
        var body = NativeUi.Stack(details, outputSection); body.Spacing = 10;
        var expander = new Expander { Name = "NawaToolActivity", Header = NativeUi.Row(_activityGlyph, _activityLabel), Content = body, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new(0), Margin = new(0, -6, 0, -8) };
        expander.PropertyChanged += (_, args) => { if (args.Property == Expander.IsExpandedProperty && expander.IsExpanded && _vm.RefreshArtifacts.CanExecute(null)) _vm.RefreshArtifacts.Execute(null); };
        expander.Classes.Add("tool-summary"); return expander;
    }
    private Button CreateTaskOptionsButton()
    {
        var button = new Button { Name = "NawaTaskOptions", Content = NativeUi.Row(NativeUi.Icon("settings", 14), NativeUi.Key(_vm.Text, "agentTaskOptions")), MinHeight = 28, Padding = new(8, 3), FontSize = 12 };
        button.Classes.Add("quiet"); button.Bind(AutomationProperties.NameProperty, NativeUi.Localize(_vm.Text, "agentTaskOptions"));
        var reasoning = NativeUi.Options(_vm.Text, "Reasoning", ["default", "off", "low", "medium", "high"], ["agentReasoningDefault", "agentReasoningOff", "agentReasoningLow", "agentReasoningMedium", "agentReasoningHigh"]);
        reasoning.HorizontalAlignment = HorizontalAlignment.Stretch;
        var approval = NativeUi.Options(_vm.Text, "ReadApproval", ["ask", "scoped-read"], ["agentAskReads", "agentWorkspaceReads"]); approval.HorizontalAlignment = HorizontalAlignment.Stretch;
        var choices = NativeUi.Repeater<AgentSkillChoice>("TaskSkills", skill =>
        {
            var label = NativeUi.Stack(NativeUi.Bound("Name"), NativeUi.Bound("AvailabilityLabel", "muted")); label.Spacing = 2;
            var check = new CheckBox { Content = label, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            check.Bind(ToggleButton.IsCheckedProperty, new Binding("Selected") { Mode = BindingMode.TwoWay }); check.Bind(IsEnabledProperty, new Binding("CanChoose"));
            ToolTip.SetTip(check, skill.Description); check.Bind(AutomationProperties.NameProperty, new Binding("Name")); return check;
        });
        var empty = NativeUi.Key(_vm.Text, "agentNoSkills", "muted"); empty.Bind(IsVisibleProperty, CountVisibility("TaskSkills.Count", inverse: true));
        var error = NativeUi.Bound("TaskOptionsError"); error.Classes.Add("error"); error.Bind(IsVisibleProperty, new Binding("TaskOptionsError") { Converter = new FuncValueConverter<string, bool>(value => !string.IsNullOrWhiteSpace(value)) });
        var contextText = new SelectableTextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }; contextText.Bind(TextBlock.TextProperty, new Binding("TaskContextDetails"));
        var captured = NativeUi.Stack(NativeUi.Bound("TaskContextSummary", "muted"), NativeUi.Key(_vm.Text, "agentCapturedContextHint", "muted"), new ScrollViewer { Content = contextText, MaxHeight = 210, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }); captured.Spacing = 7;
        var context = new Expander { Header = NativeUi.Key(_vm.Text, "agentCapturedContext"), Content = captured, HorizontalAlignment = HorizontalAlignment.Stretch };
        var condensed = NativeUi.Key(_vm.Text, "agentContextCondensed", "muted"); NativeUi.Visible(condensed, "ContextWasCondensed");
        var content = NativeUi.Stack(
            NativeUi.Key(_vm.Text, "agentTaskOptions", "label"), NativeUi.Key(_vm.Text, "agentTaskOptionsHint", "muted"),
            NativeUi.Field(_vm.Text, "agentReasoning", reasoning),
            NativeUi.Check(_vm.Text, "agentProjectInstructions", "ProjectInstructions"), NativeUi.Key(_vm.Text, "agentProjectInstructionsHint", "muted"),
            NativeUi.Field(_vm.Text, "agentReadApproval", approval, "agentReadApprovalHint"),
            new Separator(), NativeUi.Bound("SelectedSkillsLabel", "label"), NativeUi.Key(_vm.Text, "agentSkillHint", "muted"), choices, empty,
            NativeUi.Action(_vm.Text, "agentManageSkills", _shell.OpenSettings, "integrations", css: "quiet", icon: "settings"), error,
            new Separator(), context, condensed);
        content.DataContext = _vm; content.Width = 334; content.Spacing = 10;
        var scroll = new ScrollViewer { Content = content, MaxHeight = 540, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        button.Flyout = new Flyout { Content = scroll, Placement = PlacementMode.Top };
        button.Click += async (_, _) => await _vm.RefreshTaskOptions.ExecuteAsync();
        return button;
    }

    private Control ArtifactCard(AgentArtifactItem item)
    {
        var title = NativeUi.Bound("Name", "label"); title.TextTrimming = TextTrimming.CharacterEllipsis;
        var path = new SelectableTextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }; path.Bind(TextBlock.TextProperty, new Binding("Path")); path.Classes.Add("muted");
        var evidence = new SelectableTextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }; evidence.Bind(TextBlock.TextProperty, new Binding("Evidence"));
        var details = new Expander { Header = NativeUi.Key(_vm.Text, "agentOutputEvidence", "muted"), Content = new ScrollViewer { Content = evidence, MaxHeight = 190 }, HorizontalAlignment = HorizontalAlignment.Stretch };
        details.Classes.Add("tool-step");
        var actions = NativeUi.Wrap(NativeUi.Action(_vm.Text, "open", _vm.OpenArtifact, item, css: "quiet", icon: "file"), NativeUi.Action(_vm.Text, "agentCheckOutput", _vm.CheckArtifact, item, css: "quiet", icon: "search"));
        var content = NativeUi.Stack(NativeUi.Row(NativeUi.Icon("file", 16), title), NativeUi.Bound("StatusLabel"), NativeUi.Bound("DetailLabel", "muted"), path, actions, details); content.Spacing = 5;
        var card = new Border { DataContext = item, Child = content, Padding = new(12, 9), CornerRadius = new(8), Margin = new(0, 0, 0, 8) }; card.Classes.Add("chat-attachment"); return card;
    }
    private static Control ActivityStep(ToolActivityViewModel item)
    {
        var icon = new ActivityGlyph(); icon.Bind(ActivityGlyph.StatusProperty, new Binding("Status"));
        var detail = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }; detail.Bind(TextBlock.TextProperty, new Binding("Details"));
        var step = new Expander { Header = NativeUi.Bound("Tool", "muted"), Content = new ScrollViewer { Content = detail, MaxHeight = 220 }, HorizontalAlignment = HorizontalAlignment.Stretch };
        step.Classes.Add("tool-step");
        var row = new Grid { ColumnDefinitions = new("18,*"), ColumnSpacing = 7, Margin = new(1, 2) }; row.Children.Add(icon); Grid.SetColumn(step, 1); row.Children.Add(step); return row;
    }
    private Expander HistoryActivity(string id, IReadOnlyList<ToolActivityViewModel> items, IReadOnlyList<AgentArtifactItem> artifacts)
    {
        var glyph = new ActivityGlyph { Status = items.Any(item => item.Status is "error" or "failed" or "denied" or "cancelled" or "incomplete") ? "error" : "completed" };
        var label = NativeUi.Key(_vm.Text, "activity", "muted"); label.FontSize = 12;
        var details = new ItemsControl { ItemsSource = items, ItemTemplate = new FuncDataTemplate<ToolActivityViewModel>((item, _) => item is null ? new Border() : ActivityStep(item)) };
        var body = NativeUi.Stack(details); body.Spacing = 10;
        if (artifacts.Count > 0)
        {
            body.Children.Add(NativeUi.Key(_vm.Text, "agentOutputs", "label"));
            foreach (var artifact in artifacts) body.Children.Add(ArtifactCard(artifact));
        }
        var group = _historyActivities.TryGetValue(id, out var existing) ? existing : new Expander { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new(0), Margin = new(0, -6, 0, -8) };
        group.Header = NativeUi.Row(glyph, label, new TextBlock { Text = $"· {items.Count + artifacts.Count}", FontSize = 12 }); group.Content = body;
        if (!group.Classes.Contains("tool-summary")) group.Classes.Add("tool-summary"); _historyActivities[id] = group; return group;
    }

    private Control MessageView(ChatMessageViewModel message)
    {
        async void OpenLink(object? sender, MarkdownLinkEventArgs link)
        {
            if (Uri.TryCreate(link.Target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                try { await _shell.Interaction.OpenExternalAsync(uri); } catch (Exception error) { _shell.ShowError(error); }
        }
        Control body;
        if (message.IsUser)
        {
            var markdown = new MarkdownPresenter { DataContext = message }; markdown.Bind(MarkdownPresenter.TextProperty, new Binding("Content")); markdown.LinkClicked += OpenLink; body = markdown;
        }
        else
        {
            var response = new ChatResponsePresenter(_shell) { DataContext = message }; response.Bind(ChatResponsePresenter.TextProperty, new Binding("Content")); response.LinkClicked += OpenLink; body = response;
        }
        var content = new Border { Child = body, Padding = message.IsUser ? new(16, 10) : new(0), CornerRadius = new(20), HorizontalAlignment = message.IsUser ? HorizontalAlignment.Right : HorizontalAlignment.Stretch, MaxWidth = message.IsUser ? 640 : double.PositiveInfinity };
        if (message.IsUser) content.Classes.Add("chat-user-bubble");
        var copy = IconButton("copy", "copy", new AsyncCommand(() => _shell.Interaction.CopyTextAsync(message.Content), onError: _shell.ShowError)); copy.Width = 28; copy.Height = 28; copy.Padding = new(6); copy.Opacity = .62;
        copy.HorizontalAlignment = message.IsUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var actions = NativeUi.Row(copy);
        if (!message.IsUser)
        {
            var replace = new Button { Content = _vm.Text.Language switch { "ja" => "選択範囲をこの回答で置換", "ar" => "استبدال التحديد بهذا الرد", _ => "Replace selection with this response" }, Command = _vm.ReplaceSelection, Padding = new(8, 3), FontSize = 11 };
            replace.Bind(Button.CommandParameterProperty, new Binding("Content") { Source = message });
            replace.Bind(IsVisibleProperty, new Binding("IsSelectionOnly") { Source = _vm });
            replace.Bind(IsEnabledProperty, new Binding("IsRunning") { Source = _vm, Converter = NativeUi.Invert });
            replace.Classes.Add("quiet"); actions.Children.Add(replace);
        }
        var view = NativeUi.Stack(content, actions); view.Spacing = 3; view.DataContext = message;
        return view;
    }

    private Button IconButton(string label, string icon, ICommand? command = null, object? parameter = null)
    {
        var button = new Button { Content = NativeUi.Icon(icon, 18), Command = command, CommandParameter = parameter, Width = 34, Height = 34, MinHeight = 0, Padding = new(8), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        button.Classes.Add("chat-icon"); button.Bind(AutomationProperties.NameProperty, NativeUi.Localize(_vm.Text, label)); ToolTip.SetTip(button, NativeUi.Key(_vm.Text, label)); return button;
    }
    private static Binding CountVisibility(string path, bool inverse = false) => new(path) { Converter = new FuncValueConverter<int, bool>(count => inverse ? count == 0 : count > 0) };
    private void MessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_refreshPending || _disposed) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(() => { _refreshPending = false; if (!_disposed) RefreshTranscript(); }, DispatcherPriority.Background);
    }
    private void RefreshTranscript()
    {
        foreach (var removed in _messageViews.Keys.Where(item => !_vm.Messages.Contains(item)).ToArray())
        {
            removed.PropertyChanged -= MessageChanged;
            foreach (var response in _messageViews[removed].GetVisualDescendants().OfType<ChatResponsePresenter>()) response.Dispose();
            _messageViews.Remove(removed);
        }
        foreach (var removed in _historyActivities.Keys.Where(id => !_vm.SavedActivity.ContainsKey(id) && !_vm.SavedArtifacts.ContainsKey(id)).ToArray()) _historyActivities.Remove(removed);
        foreach (var message in _vm.Messages)
            if (!_messageViews.ContainsKey(message)) { _messageViews[message] = MessageView(message); message.PropertyChanged += MessageChanged; }
        // The one activity summary belongs above the current turn's assistant output.
        // Reuse it so the user's expansion choice survives streaming updates.
        _transcript.Children.Clear();
        var lastUser = -1;
        for (var i = 0; i < _vm.Messages.Count; i++) if (_vm.Messages[i].IsUser) lastUser = i;
        for (var i = 0; i < _vm.Messages.Count; i++)
        {
            var id = _vm.Messages[i].Id;
            var saved = _vm.SavedActivity.TryGetValue(id, out var foundActivity) ? foundActivity : [];
            var artifacts = _vm.SavedArtifacts.TryGetValue(id, out var foundArtifacts) ? foundArtifacts : [];
            if (i < lastUser && !_vm.Messages[i].IsUser && (saved.Count > 0 || artifacts.Count > 0))
                _transcript.Children.Add(HistoryActivity(id, saved, artifacts));
            _transcript.Children.Add(_messageViews[_vm.Messages[i]]);
            if (i < lastUser && _vm.Messages[i].IsUser && artifacts.Count > 0) _transcript.Children.Add(HistoryActivity(id, saved, artifacts));
            if (i == lastUser) _transcript.Children.Add(_activity);
        }
        if (lastUser < 0) _transcript.Children.Add(_activity);
        _welcome.IsVisible = _vm.Messages.Count == 0 && !_vm.IsRunning;
        UpdateSession(); FollowTail();
    }
    private void MessageChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(ChatMessageViewModel.Content)) FollowTail(); }
    private void ActivityChanged(object? sender, NotifyCollectionChangedEventArgs e) { UpdateSession(); FollowTail(); }
    private void WorkspacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateSession();
    private void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatSessionViewModel.IsRunning) or nameof(ChatSessionViewModel.Title) or nameof(ChatSessionViewModel.Mode) or nameof(ChatSessionViewModel.WorkspaceId) or nameof(ChatSessionViewModel.FilePath) or nameof(ChatSessionViewModel.Status) or nameof(ChatSessionViewModel.Error)) UpdateSession();
        if (e.PropertyName is nameof(ChatSessionViewModel.SavedActivity) or nameof(ChatSessionViewModel.SavedArtifacts)) MessagesChanged(null, new(NotifyCollectionChangedAction.Reset));
    }
    private void LanguageChanged() { _vm.RefreshTaskLabels(); UpdateSession(); }
    private void UpdateSession()
    {
        _title.Text = _vm.Mode == "file" && _vm.ConversationId.Length == 0
            ? _vm.FilePath.Length > 0 ? Path.GetFileName(_vm.FilePath) : _shell.Documents.FirstOrDefault(document => document.Id == _vm.DocumentId)?.Title ?? _vm.Text["fileChat"]
            : _vm.Title;
        _workspaceLabel.Text = _vm.Workspaces.FirstOrDefault(workspace => workspace.Id == _vm.WorkspaceId)?.Name ?? _vm.Text["workspace"];
        _shortcut.Text = _vm.Text[_vm.IsRunning ? "stopShortcutHint" : "sendShortcutHint"];
        var outcomeKey = _vm.Status switch { "incomplete" => "responseIncomplete", "cancelled" => "cancelled", "failed" => "failed", "save-failed" => "saveFailed", _ => "" };
        _outcome.IsVisible = !_vm.IsRunning && _vm.Error.Length == 0 && outcomeKey.Length > 0;
        _outcome.Text = outcomeKey.Length == 0 ? "" : _vm.Text[outcomeKey];
        _activity.IsVisible = _vm.Activity.Count > 0 || _vm.CurrentArtifacts.Count > 0 || _vm.IsRunning;
        _activityGlyph.Status = _vm.IsRunning ? "running" : _vm.Activity.Any(item => item.Status is "error" or "failed" or "denied" or "cancelled" or "incomplete") ? "error" : "completed";
        _activityLabel.Text = _vm.IsRunning ? _vm.Text["working"] : $"{_vm.Text["activity"]} · {_vm.Activity.Count + _vm.CurrentArtifacts.Count}";
        _welcome.IsVisible = _vm.Messages.Count == 0 && !_vm.IsRunning;
    }
    private void UpdateSize()
    {
        var small = Bounds.Width > 0 && Bounds.Width < 650;
        _model.MinWidth = _sidebar ? 90 : 110; _model.MaxWidth = _sidebar ? Math.Clamp(Bounds.Width - 180, 100, 160) : small ? 190 : 240; _modes.MinWidth = 112; _modes.MaxWidth = _sidebar ? 136 : small ? 150 : 190;
        _workspaceLabel.IsVisible = !small;
        _footer.Margin = new(_sidebar ? 12 : small ? 16 : 32, 4, _sidebar ? 12 : small ? 16 : 32, 12);
        _readingColumn.Padding = new(small ? 16 : 32, 24, small ? 16 : 32, 32);
        _footerScroll.MaxHeight = Bounds.Height > 0 ? Math.Max(180, Bounds.Height * .6) : double.PositiveInfinity;
        UpdatePattern();
    }
    private static TextBlock ComposerChoiceLabel()
    {
        var label = NativeUi.Bound("Name"); label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis; return label;
    }
    private void TranscriptLayoutUpdated(object? sender, EventArgs e) => UpdatePattern();
    private void UpdatePattern()
    {
        var available = Math.Max(0, _scroll.Viewport.Height - _transcript.DesiredSize.Height - 60);
        var visible = available >= 64;
        _pattern.IsVisible = visible; _patternSpace.IsVisible = visible;
        _patternSpace.Height = Math.Min(220, available);
        var gutter = Bounds.Width < 650 ? 16 : 32;
        var readingWidth = Math.Min(800, Math.Max(0, Bounds.Width - 2 * gutter));
        _patternSpace.Width = Math.Min(300, readingWidth);
        _patternSpace.Margin = new(0, 0, Math.Max(gutter, (Bounds.Width - readingWidth) / 2), 32);
    }
    private void ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (!_autoScrolling && Math.Abs(e.OffsetDelta.Y) > .1) _followTail = _scroll.Extent.Height - _scroll.Viewport.Height - _scroll.Offset.Y < 64;
        _jumpLatest.IsVisible = !_followTail && _vm.Messages.Count > 0;
        if (Math.Abs(e.ExtentDelta.Y) > .1) FollowTail();
        UpdatePattern();
    }
    private void FollowTail()
    {
        if (_scrollPending || !_followTail || _disposed) return;
        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false; if (!_followTail || _disposed) return;
            _autoScrolling = true; try { _scroll.ScrollToEnd(); } finally { _autoScrolling = false; }
        }, DispatcherPriority.Background);
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _vm.Messages.CollectionChanged -= MessagesChanged; _vm.Activity.CollectionChanged -= ActivityChanged; _vm.CurrentArtifacts.CollectionChanged -= ActivityChanged; _vm.Workspaces.CollectionChanged -= WorkspacesChanged;
        _vm.PropertyChanged -= SessionChanged; _vm.Text.Changed -= LanguageChanged; _scroll.ScrollChanged -= ScrollChanged;
        _transcript.LayoutUpdated -= TranscriptLayoutUpdated;
        foreach (var glyph in this.GetVisualDescendants().OfType<ActivityGlyph>()) glyph.Dispose(); _activityGlyph.Dispose();
        foreach (var message in _messageViews.Keys)
        {
            message.PropertyChanged -= MessageChanged;
            foreach (var response in _messageViews[message].GetVisualDescendants().OfType<ChatResponsePresenter>()) response.Dispose();
        }
        _messageViews.Clear(); _historyActivities.Clear();
    }
}

/// <summary>A small native activity glyph; its timer runs only while visible and busy.</summary>
internal sealed class ActivityGlyph : Control, IDisposable
{
    public static readonly StyledProperty<string> StatusProperty = AvaloniaProperty.Register<ActivityGlyph, string>(nameof(Status), "completed");
    private static readonly Geometry Arc = Geometry.Parse("M8 1.5 A6.5 6.5 0 1 1 1.5 8");
    private readonly DispatcherTimer _timer;
    private double _angle;
    private bool _disposed;
    public ActivityGlyph()
    {
        Width = 16; Height = 16; VerticalAlignment = VerticalAlignment.Center; IsHitTestVisible = false;
        _timer = new() { Interval = TimeSpan.FromMilliseconds(70) };
        _timer.Tick += (_, _) => { if (!IsEffectivelyVisible || !Busy) { _timer.Stop(); return; } _angle = (_angle + 24) % 360; InvalidateVisual(); };
        AttachedToVisualTree += (_, _) => UpdateTimer(); DetachedFromVisualTree += (_, _) => _timer.Stop();
        LayoutUpdated += (_, _) => UpdateTimer();
    }
    public string Status { get => GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    private bool Busy => Status is "running" or "started" or "pending";
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StatusProperty || change.Property == IsVisibleProperty) { InvalidateVisual(); UpdateTimer(); }
    }
    private void UpdateTimer()
    {
        if (_timer is null) return;
        var active = !_disposed && Busy && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null;
        if (_timer.IsEnabled != active) _timer.IsEnabled = active;
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var brush = this.TryFindResource("NawaMuted", out var resource) && resource is IBrush value ? value : Brushes.Gray;
        var pen = new Pen(brush, 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        if (Busy) { using (context.PushTransform(new RotateTransform(_angle, 8, 8).Value)) context.DrawGeometry(null, pen, Arc); }
        else if (Status is "error" or "failed" or "denied" or "cancelled" or "incomplete") { context.DrawEllipse(null, pen, new Point(8, 8), 6.5, 6.5); context.DrawLine(pen, new(8, 4), new(8, 8.5)); context.DrawLine(pen, new(8, 11), new(8, 11.1)); }
        else { context.DrawEllipse(null, pen, new Point(8, 8), 6.5, 6.5); context.DrawLine(pen, new(4.5, 8), new(7, 10.4)); context.DrawLine(pen, new(7, 10.4), new(11.5, 5.8)); }
    }
    public void Dispose() { _disposed = true; _timer.Stop(); }
}
