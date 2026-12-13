using System.ComponentModel;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nawa.Desktop.Controls;
using Nawa.Documents;
using Nawa.Presentation.Infrastructure;
using Nawa.Presentation.ViewModels;

namespace Nawa.Desktop.Views;

public sealed partial class SlideEditorView : UserControl, IDisposable, IPdfDocumentEditor
{
    private readonly DocumentTabViewModel vm;
    private readonly SlideRenderer renderer = new();
    private readonly ListBox slideList = new() { Name = "NawaSlideThumbnails", Width = 160, SelectionMode = SelectionMode.Multiple };
    private readonly ContentControl inspector = new();
    private readonly Expander formatPane = new() { Name = "NawaSlideFormatPane", IsExpanded = false, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Canvas surface = new() { Name = "NawaSlideCanvas", Focusable = true, Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight };
    private readonly Image picture = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Border selection = new() { BorderBrush = Brush.Parse("#E06446"), BorderThickness = new(2), Background = Brushes.Transparent, IsHitTestVisible = false, IsVisible = false };
    private Bitmap? bitmap;
    private JsonObject[] slides = [];
    private string selectedSlide = "", selectedShape = "";
    private bool updating, attached;
    private long loadVersion;
    private Point? dragStart;
    private Rect dragBounds;
    private double slideWidth = 1280, slideHeight = 720;
    private TextBox? textEditor;
    private readonly TextBox notesBox = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90 };
    public SlideEditorView(DocumentTabViewModel model)
    {
        vm = model; surface.Children.Add(picture); surface.Children.Add(selection); surface.Children.Add(selectionAdorners); surface.Children.Add(inkPreview);
        var root = new Grid { RowDefinitions = new("Auto,*,Auto,Auto"), ColumnDefinitions = new("160,*,230") };
        var toolbar = Toolbar(); Grid.SetColumnSpan(toolbar, 3); root.Children.Add(toolbar);
        Grid.SetRow(slideList, 1); root.Children.Add(slideList);
        // Slide pixels, object bounds and ink points share document coordinates;
        // shell RTL changes chrome only, never the authored slide or hit testing.
        var canvasHost = new Viewbox { Name = "NawaSlideCanvasViewport", Child = surface, Stretch = Stretch.Uniform, Margin = new(20), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        Grid.SetRow(canvasHost, 1); Grid.SetColumn(canvasHost, 1); root.Children.Add(canvasHost);
        var properties = new ScrollViewer { Name = "NawaSlideInspectorScroll", Content = inspector, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new(8) };
        formatPane.Header = L("Format object", "オブジェクトの書式", "تنسيق العنصر"); formatPane.Content = properties; AutomationProperties.SetName(formatPane, formatPane.Header?.ToString());
        Grid.SetRow(formatPane, 1); Grid.SetColumn(formatPane, 2); root.Children.Add(formatPane);
        var notes = new Expander { Header = L("Speaker notes", "発表者ノート", "ملاحظات المتحدث"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(6) };
        notesBox.IsReadOnly = !vm.CanSave;
        notes.Content = notesBox; Grid.SetRow(notes, 3); Grid.SetColumnSpan(notes, 3); root.Children.Add(notes); Content = root;
        var compactWorkspace = false; var compactPaneExpanded = false; var widePaneExpanded = false; var changingLayout = false;
        void ArrangeWorkspace()
        {
            var compact = Bounds.Width is > 0 and < 820;
            if (compactWorkspace != compact)
            {
                changingLayout = true; compactWorkspace = compact; formatPane.IsExpanded = compact ? compactPaneExpanded : widePaneExpanded; changingLayout = false;
            }
            var outlineWidth = compact ? (Bounds.Width < 520 ? 96 : 104) : 160;
            slideList.Width = outlineWidth; root.ColumnDefinitions[0].Width = new(outlineWidth); root.ColumnDefinitions[2].Width = new(compact || !formatPane.IsExpanded ? 0 : 230);
            Grid.SetRow(formatPane, compact ? 2 : 1); Grid.SetColumn(formatPane, compact ? 0 : 2); Grid.SetColumnSpan(formatPane, compact ? 3 : 1);
            // The same inspector controls move below the canvas. They stay reachable
            // without consuming the entire slide area when file chat is also open.
            properties.MaxHeight = compact ? Math.Clamp(Math.Max(0, Bounds.Height - 194) * .35, 48, 200) : double.PositiveInfinity;
            formatPane.MaxHeight = compact ? properties.MaxHeight + 64 : double.PositiveInfinity;
            canvasHost.Margin = new(compact ? Bounds.Width < 520 ? 2 : 8 : 20);
        }
        formatPane.PropertyChanged += (_, change) => { if (change.Property == Expander.IsExpandedProperty && !changingLayout) { if (compactWorkspace) compactPaneExpanded = formatPane.IsExpanded; else widePaneExpanded = formatPane.IsExpanded; ArrangeWorkspace(); } };
        SizeChanged += (_, _) => ArrangeWorkspace(); AttachedToVisualTree += (_, _) => ArrangeWorkspace();
        slideList.SelectionChanged += (_, _) => { if (!updating && slideList.SelectedItem is JsonObject slide) { EndShapeText(); CancelInk(); selectedSlide = slide.Text("id"); ClearObjectSelection(); Render(); UpdateInspector(); UpdateNotes(); } };
        ConfigureSlideNavigation();
        notesBox.TextChanged += (_, _) => { if (!updating && Current is not null) vm.StageOperation("slides.notes." + selectedSlide, "set_slide_notes", new() { ["slideId"] = selectedSlide, ["text"] = notesBox.Text ?? "" }); };
        AttachedToVisualTree += async (_, _) => { if (attached) return; attached = true; vm.PropertyChanged += Changed; vm.Text.Changed += LanguageChanged; await Reload(); UpdateNotes(); };
        DetachedFromVisualTree += (_, _) => { EndShapeText(); CancelInk(); attached = false; vm.PropertyChanged -= Changed; vm.Text.Changed -= LanguageChanged; };
        surface.PointerPressed += Pressed; surface.PointerMoved += Moved; surface.PointerReleased += Released;
        surface.PointerCaptureLost += (_, _) => { if (drawingInk) CancelInk(); if (dragStart is not null) { dragStart = null; gesture = ""; gestureTransforms = null; Render(); } };
        surface.KeyDown += SlideKeyDown;
    }
    private string L(string en, string ja, string ar) => vm.Text.Language switch { "ja" => ja, "ar" => ar, _ => en };
    private JsonObject? Current => slides.FirstOrDefault(s => s.Text("id") == selectedSlide);
    private JsonObject? Shape => EditableObjects().FirstOrDefault(s => s.Text("id") == selectedShape);
    private async void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DocumentTabViewModel.Structure))
        {
            // A document event and an explicit Apply can both refresh the same
            // revision. Such a refresh must not close the next table-cell caret
            // that was opened after applying the preceding cell.
            if (editingRevision != vm.Revision) EndShapeText(stage: false);
            CancelInk(); await Reload(); UpdateNotes();
        }
        else if (args.PropertyName == nameof(DocumentTabViewModel.DraftGeneration) && slideTextEditor is null) Render();
        else if (args.PropertyName == nameof(DocumentTabViewModel.CanSave)) { if (slideTextEditor is not null) slideTextEditor.IsReadOnly = !vm.CanSave; RefreshRibbonSelection(); UpdateInspector(); notesBox.IsReadOnly = !vm.CanSave; }
    }
    private void UpdateNotes() { updating = true; notesBox.Text = vm.PendingOperation("slides.notes." + selectedSlide)?.Text("text") ?? Current?.Text("notes") ?? ""; updating = false; }
    private void LanguageChanged() { UpdateInspector(); }
    private async Task Reload()
    {
        var request = ++loadVersion; var revision = vm.Revision;
        try
        {
            var bytes = await vm.ReadBytesAsync(); if (request != loadVersion || revision != vm.Revision) return;
            slides = vm.Structure["slides"].Objects().Select(s => s.Copy()).ToArray();
            renderer.LoadImages(bytes, slides.SelectMany(s => s["shapes"].Objects()).Select(s => s.Text("imagePart")).Where(p => p.Length > 0));
            slideWidth = vm.Structure.Number("widthEmu", 12192000) / 9525d; slideHeight = vm.Structure.Number("heightEmu", 6858000) / 9525d;
            if (slides.All(s => s.Text("id") != selectedSlide)) selectedSlide = slides.FirstOrDefault().Text("id");
            surface.Width = picture.Width = slideWidth; surface.Height = picture.Height = slideHeight;
            var navigationSelection = SelectedSlideIds().ToHashSet(StringComparer.Ordinal); updating = true;
            slideList.ItemsSource = slides;
            ResetThumbnails(); slideList.ItemTemplate = new FuncDataTemplate<JsonObject>((slide, _) => SlideThumbnail(slide));
            var kept = slides.Where(s => navigationSelection.Contains(s.Text("id"))).ToArray();
            if (kept.Length > 0 && slideList.SelectedItems is { } selectedItems) { selectedItems.Clear(); foreach (var slide in kept) selectedItems.Add(slide); }
            else slideList.SelectedItem = Current;
            updating = false; Render(); UpdateInspector();
        }
        catch (Exception error) { vm.ReportError(error); }
    }
    private JsonObject ForRendering(JsonObject slide)
    {
        var data = slide.Copy();
        ApplyGesturePreview(data);
        if (erasedInk.Count > 0 && data["shapes"] is JsonArray objects) foreach (var shape in objects.OfType<JsonObject>().Where(shape => erasedInk.Contains(shape.Text("id"))).ToArray()) objects.Remove(shape);
        foreach (var shape in data["shapes"].Objects()) if (vm.Elements.FirstOrDefault(e => e.ParentId == slide.Text("id") && e.Id == shape.Text("id")) is { IsChanged: true } element) shape["text"] = element.Text;
        foreach (var shape in data["shapes"].Objects())
        {
            var key = "slides.rich." + slide.Text("id") + "." + shape.Text("id");
            if (vm.PendingOperation(key) is { } draft) ApplyRichPreview(shape, draft);
            if (shape["tableCells"] is not JsonArray tableRows) continue;
            for (var row = 0; row < tableRows.Count; row++) for (var column = 0; column < (tableRows[row] as JsonArray)?.Count; column++)
                if (tableRows[row]?[column] is JsonObject cell && vm.PendingOperation(key + "." + row + "." + column) is { } cellDraft) ApplyRichPreview(cell, cellDraft);
        }
        if (slideTextEditor is not null && slide.Text("id") == editingSlide)
            foreach (var shape in data["shapes"].Objects().Where(shape => shape.Text("id") == editingShape))
                if (editingRow >= 0 && shape["tableCells"]?[editingRow]?[editingColumn] is JsonObject cell) { cell["paragraphs"] = new JsonArray(); cell["text"] = ""; }
                else { shape["paragraphs"] = new JsonArray(); shape["text"] = ""; }
        return data;
    }
    private void Render()
    {
        if (Current is not { } slide) return;
        try { var png = renderer.Png(ForRendering(slide), slideWidth, slideHeight); using var input = new MemoryStream(png); var next = new Bitmap(input); var old = bitmap; bitmap = next; picture.Source = next; old?.Dispose(); UpdateSelection(); }
        catch (Exception error) { vm.ReportError(error); }
    }
    private void UpdateSelection()
    {
        if (Shape?.Text("kind") == "table" && Shape["tableCells"] is JsonArray { Count: > 0 } rows) { selectedTableRow = Math.Clamp(selectedTableRow, 0, rows.Count - 1); if (rows[selectedTableRow] is JsonArray { Count: > 0 } cells) selectedTableColumn = Math.Clamp(selectedTableColumn, 0, cells.Count - 1); }
        RefreshObjectAdorners();
        RefreshRibbonSelection();
        selection.IsVisible = false;
    }
    private void SetSelection(Rect rect) { Canvas.SetLeft(selection, rect.X); Canvas.SetTop(selection, rect.Y); selection.Width = rect.Width; selection.Height = rect.Height; }
    private Control Toolbar() => BuildRibbon();
    private Button Action(string text, Func<Task> action, bool mutating = true)
    {
        var button = new Button { Content = text, Padding = new(9, 5), MinHeight = 30, IsEnabled = !mutating || vm.CanSave };
        AutomationProperties.SetName(button, text);
        button.Click += async (_, _) => await Guard(action); return button;
    }
    private Button Menu(string text, Func<Control> create)
    {
        var button = new Button { Content = text, Padding = new(9, 5), MinHeight = 30 };
        button.Classes.Add("ribbon-dropdown");
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => { try { button.Flyout = new Flyout { Content = new ScrollViewer { Content = create(), MaxHeight = 560, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Placement = PlacementMode.Bottom }; button.Flyout.ShowAt(button); } catch (Exception error) { vm.ReportError(error); } }; return button;
    }
    private async Task Guard(Func<Task> action) { try { await action(); } catch (Exception error) { vm.ReportError(error); } }
    private async Task Run(string operation, JsonObject args)
    {
        if (!vm.CanSave || vm.IsClosing) throw new InvalidOperationException(vm.Text["readOnly"]);
        EndShapeText(); args["slideId"] ??= selectedSlide;
        if (vm.HasLocalDraft) await vm.ApplyDraftsAsync();
        await vm.ExecuteAsync(operation, args);
    }
    private Control TableMenu()
    {
        var rows = new TextBox { AcceptsReturn = true, MinHeight = 160, MinWidth = 350, Text = L("Name\tValue\nRevenue\t1250", "項目\t値\n売上\t1250", "الاسم\tالقيمة\nالإيرادات\t1250") };
        return NativeUi.Stack(new TextBlock { Text = L("Paste tab-separated rows", "タブ区切りの行を貼り付け", "الصق الصفوف المفصولة بعلامات تبويب") }, rows, Action(L("Insert", "挿入", "إدراج"), () => Run("insert_table", new() { ["rows"] = new JsonArray((rows.Text ?? "").Replace("\r\n", "\n").Split('\n').Select(row => (JsonNode)new JsonArray(row.Split('\t').Select(cell => (JsonNode?)JsonValue.Create(cell)).ToArray())).ToArray()), ["width"] = 8, ["height"] = 3 })));
    }
    private Control SlideMenu()
    {
        var background = new TextBox { Text = Current?.Text("background", "#FFFFFF"), Width = 150 };
        var index = Array.FindIndex(slides, s => s.Text("id") == selectedSlide);
        return NativeUi.Stack(NativeUi.Row(background, Action(L("Background", "背景", "الخلفية"), () => Run("set_background", new() { ["color"] = background.Text }))),
            Action(L("Move earlier", "前へ移動", "نقل إلى السابق"), () => Run("move_slide", new() { ["index"] = Math.Max(0, index - 1) })), Action(L("Move later", "後へ移動", "نقل إلى التالي"), () => Run("move_slide", new() { ["index"] = Math.Min(slides.Length - 1, index + 1) })),
            Menu(L("Transition and timing", "切り替えとタイミング", "الانتقال والتوقيت"), TransitionMenu), Menu(L("Master layout", "マスターレイアウト", "التخطيط الرئيسي"), LayoutMenu),
            Action("16:9", () => Run("set_slide_size", new() { ["width"] = 13.333333, ["height"] = 7.5 })), Action("4:3", () => Run("set_slide_size", new() { ["width"] = 10, ["height"] = 7.5 })));
    }
    private Control ChartMenu(bool update)
    {
        var existing = update ? Shape?["chart"] as JsonObject : null;
        var type = new ComboBox { ItemsSource = ChartEditorData.Labels(vm.Text.Language), SelectedIndex = Math.Max(0, Array.IndexOf(ChartEditorData.Types, existing?["type"]?.ToString() ?? "column")) };
        var title = new TextBox { Text = existing?["title"]?.ToString() ?? L("Chart", "グラフ", "مخطط"), PlaceholderText = L("Title", "タイトル", "العنوان") };
        var data = new TextBox { AcceptsReturn = true, MinHeight = 160, MinWidth = 350, Text = existing is not null ? ChartEditorData.ToTable(existing) : L("Category\tSales\nQ1\t10\nQ2\t20", "項目\t売上\n第1期\t10\n第2期\t20", "الفئة\tالمبيعات\nالربع الأول\t10\nالربع الثاني\t20") };
        return NativeUi.Stack(type, title, new TextBlock { Text = L("Tab-separated table with a header. Scatter: X then Y. Bubble: X then Y/size pairs. Stock: category then Open/High/Low/Close. Combination: columns plus lines.", "見出し付きのタブ区切り表です。散布図：X・Y。バブル：X と Y・サイズの組。株価：項目と始値・高値・安値・終値。組み合わせ：縦棒と折れ線。", "جدول مفصول بعلامات تبويب مع رأس. المبعثر: X ثم Y. الفقاعي: X ثم أزواج Y والحجم. الأسهم: الفئة ثم الافتتاح/الأعلى/الأدنى/الإغلاق. المركب: أعمدة وخطوط."), TextWrapping = TextWrapping.Wrap, MaxWidth = 450 }, data,
            Action(L("Apply chart", "グラフを適用", "تطبيق المخطط"), () =>
            {
                var args = ChartEditorData.Parse(ChartEditorData.Types[Math.Max(0, type.SelectedIndex)], title.Text ?? "", data.Text ?? "");
                if (update) args["shapeId"] = selectedShape; else { args["x"] = 1; args["y"] = 1.5; args["width"] = 9; args["height"] = 5; }
                return Run(update ? "update_chart" : "insert_chart", args);
            }));
    }
    private void UpdateInspector()
    {
        textEditor = null;
        if (Shape is not { } shape || !shape.Bool("editable")) { inspector.Content = new TextBlock { Text = L("Select an object to edit. Drag to move; drag its bottom-right corner to resize.", "オブジェクトを選択して編集します。ドラッグで移動、右下隅をドラッグしてサイズを変更します。", "حدد عنصرًا لتحريره. اسحبه لنقله، واسحب زاويته السفلية اليمنى لتغيير الحجم."), TextWrapping = TextWrapping.Wrap }; return; }
        var panel = NativeUi.Stack(new TextBlock { Text = shape.Text("name"), FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Menu(L("Animation", "アニメーション", "حركة"), AnimationMenu));
        if (shape.Text("kind") == "image") panel.Children.Add(Menu(L("Crop picture", "画像をトリミング", "اقتصاص الصورة"), CropMenu));
        if (shape.Text("kind") == "model3d") panel.Children.Add(Action(L("Rotate 3D model", "3D モデルを回転", "تدوير النموذج ثلاثي الأبعاد"), ModelView, false));
        if (shape.Text("kind") == "media") panel.Children.Add(Action(L("Play media", "メディアを再生", "تشغيل الوسائط"), PreviewMedia, false));
        if (shape.Text("kind") == "chart") panel.Children.Add(Menu(L("Edit chart data", "グラフデータを編集", "تحرير بيانات المخطط"), () => ChartMenu(true)));
        if (shape.Text("kind") == "table")
        {
            var rows = shape["tableCells"] as JsonArray ?? [];
            int Columns(int index) => Math.Max(1, (rows.ElementAtOrDefault(index) as JsonArray)?.Count ?? 1);
            var row = new NumericUpDown { Minimum = 1, Maximum = Math.Max(1, rows.Count), Value = selectedTableRow + 1, Width = 75, ShowButtonSpinner = false };
            var column = new NumericUpDown { Minimum = 1, Maximum = Columns(selectedTableRow), Value = selectedTableColumn + 1, Width = 75, ShowButtonSpinner = false };
            row.ValueChanged += (_, _) => { var maximum = Columns((int)(row.Value ?? 1) - 1); column.Maximum = maximum; column.Value = Math.Clamp(column.Value ?? 1, 1, maximum); };
            panel.Children.Add(NativeUi.Stack(NativeUi.Row(Field(L("Row", "行", "صف"), row), Field(L("Column", "列", "عمود"), column)),
                Action(L("Edit cell on slide", "スライド上でセルを編集", "تحرير الخلية على الشريحة"), async () =>
                {
                    var target = (Row: (int)(row.Value ?? 1) - 1, Column: (int)(column.Value ?? 1) - 1);
                    if (!EditableTableCells(shape).Contains(target)) throw new InvalidOperationException(L("Choose the first cell of a merged area.", "結合範囲の先頭セルを選択してください。", "اختر الخلية الأولى في المنطقة المدمجة."));
                    selectedTableRow = target.Row; selectedTableColumn = target.Column; await BeginTextAtAsync(target.Row, target.Column);
                }), Menu(L("Rows / columns", "行／列", "الصفوف والأعمدة"), TableLayoutMenu), Menu(L("Cell styles", "セルのスタイル", "أنماط الخلايا"), TableStyleMenu)));
        }
        if (vm.Elements.FirstOrDefault(e => e.ParentId == selectedSlide && e.Id == selectedShape) is { } element)
        {
            textEditor = new TextBox { Name = "NawaSlideObjectText", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, IsReadOnly = true, ClearSelectionOnLostFocus = false };
            AutomationProperties.SetName(textEditor, L("Object text", "オブジェクトのテキスト", "نص العنصر"));
            textEditor.Bind(TextBox.TextProperty, new Binding("Text") { Source = element, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }); panel.Children.Add(textEditor);
            panel.Children.Add(Action(L("Edit text on slide", "スライド上で文字を編集", "تحرير النص على الشريحة"), BeginShapeTextAsync));
        }
        NumericUpDown Number(double value) => new() { Value = (decimal)value, Minimum = -100, Maximum = 100, Increment = .1m, FormatString = "0.##", Width = 92, ShowButtonSpinner = false };
        var x = Number(shape.Number("x")); var y = Number(shape.Number("y")); var width = Number(shape.Number("width", 4)); var height = Number(shape.Number("height", 1));
        panel.Children.Add(NativeUi.Row(Field("X", x), Field("Y", y))); panel.Children.Add(NativeUi.Row(Field(L("Width", "幅", "العرض"), width), Field(L("Height", "高さ", "الارتفاع"), height)));
        panel.Children.Add(Action(L("Apply position", "位置を適用", "تطبيق الموضع"), () => Run("set_shape_bounds", new() { ["shapeId"] = selectedShape, ["x"] = (double)(x.Value ?? 0), ["y"] = (double)(y.Value ?? 0), ["width"] = (double)(width.Value ?? 4), ["height"] = (double)(height.Value ?? 1) })));
        var fill = new TextBox { Text = shape.Text("fill", "transparent") }; var color = new TextBox { Text = "#111111" }; var size = new NumericUpDown { Minimum = 1, Maximum = 400, Value = 24, Width = 100, ShowButtonSpinner = false };
        panel.Children.Add(Field(L("Fill · RGB or transparent", "塗りつぶし · RGB または transparent", "التعبئة · RGB أو transparent"), fill)); panel.Children.Add(Field(L("Text color", "文字色", "لون النص"), color)); panel.Children.Add(Field(L("Font size", "文字サイズ", "حجم الخط"), size));
        panel.Children.Add(Action(L("Apply style", "書式を適用", "تطبيق النمط"), () => Run("format_shape", new() { ["shapeId"] = selectedShape, ["fill"] = fill.Text, ["color"] = color.Text, ["fontSize"] = (double)(size.Value ?? 24) })));
        panel.Children.Add(Action(L("Bring to front", "最前面へ", "إحضار إلى الأمام"), () => Run("order_shape", new() { ["shapeId"] = selectedShape, ["direction"] = "front" }))); panel.Children.Add(Action(L("Send to back", "最背面へ", "إرسال إلى الخلف"), () => Run("order_shape", new() { ["shapeId"] = selectedShape, ["direction"] = "back" })));
        panel.Children.Add(Action(L("Duplicate object", "オブジェクトを複製", "تكرار العنصر"), () => Run("duplicate_shape", new() { ["shapeId"] = selectedShape }))); panel.Children.Add(Action(L("Delete object", "オブジェクトを削除", "حذف العنصر"), () => Run("delete_shape", new() { ["shapeId"] = selectedShape })));
        inspector.Content = panel;
    }
    private static Control Field(string label, Control control) => new StackPanel { Spacing = 3, Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, control } };
    private void Pressed(object? sender, PointerPressedEventArgs args) => ObjectPressed(args);
    private void Moved(object? sender, PointerEventArgs args) => ObjectMoved(args);
    private async void Released(object? sender, PointerReleasedEventArgs args) => await ObjectReleased(args);
    private void FocusShapeText(bool selectAll = false) => _ = Guard(BeginShapeTextAsync);
    private async Task InsertPicture()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L("Insert picture", "画像を挿入", "إدراج صورة"), FileTypeFilter = [FilePickerFileTypes.ImageAll] }); if (files.Count == 0) return;
        await using var input = await files[0].OpenReadAsync(); var data = await ReadBounded(input, 16 * 1024 * 1024);
        await Run("insert_image", new() { ["base64"] = Convert.ToBase64String(data), ["extension"] = Path.GetExtension(files[0].Name).TrimStart('.'), ["name"] = files[0].Name, ["x"] = 1, ["y"] = 1, ["width"] = 5, ["height"] = 3 });
    }
    private async Task Present()
    {
        if (slides.Length == 0) return;
        if (vm.HasLocalDraft) { await vm.ApplyDraftsAsync(); await Reload(); }
        var bytes = await vm.ReadBytesAsync(); var deck = slides.Select(ForRendering).ToArray();
        var window = new SlideShowWindow(bytes, deck, slideWidth, slideHeight, Math.Max(0, Array.FindIndex(slides, s => s.Text("id") == selectedSlide)), vm.Title, vm.Text.Language); window.Show();
    }
    public void Dispose() { EndShapeText(); ResetThumbnails(); CancelInk(); bitmap?.Dispose(); renderer.Dispose(); }
    public async Task<byte[]> GetPdfAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); await vm.PrepareChatSnapshotAsync();
        var revision = vm.Revision; var generation = vm.DraftGeneration; var bytes = await vm.ReadBytesAsync(cancellationToken);
        var output = await NativeDocumentRenderer.RenderPdfAsync("slides", bytes, cancellationToken: cancellationToken);
        if (vm.Revision != revision || vm.DraftGeneration != generation) throw new InvalidOperationException(vm.Text["documentChangedDuringClose"]);
        return output;
    }
}
