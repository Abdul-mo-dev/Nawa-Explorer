using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Nawa.Desktop.Controls;

/// <summary>A native accessible CheckBox with Explorer-sized artwork and an ample pointer target.</summary>
public sealed class ExplorerSelectionBox : CheckBox
{
    protected override Type StyleKeyOverride => typeof(CheckBox);
    public ExplorerSelectionBox()
    {
        Width = Height = 24; MinWidth = MinHeight = 0; Padding = new(0);
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        Template = new FuncControlTemplate<ExplorerSelectionBox>((control, _) =>
        {
            var tick = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M2 6l3 3 7-7"), Stroke = Brushes.White, StrokeThickness = 1.4,
                Width = 12, Height = 12, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var square = new Border { Name = "NawaSourceCheckGlyph", Width = 14, Height = 14, CornerRadius = new(2), BorderThickness = new(1), Child = tick,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            square.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("ExplorerSecondaryText"));
            void Refresh()
            {
                var selected = control.IsChecked == true;
                square.Background = selected ? Brush.Parse("#0078D4") : Brushes.Transparent; tick.IsVisible = selected;
                square.Opacity = control.IsEnabled ? 1 : .45;
            }
            control.PropertyChanged += (_, args) => { if (args.Property == IsCheckedProperty || args.Property == IsEnabledProperty) Refresh(); }; Refresh();
            return new Border { Background = Brushes.Transparent, Child = square, Width = 24, Height = 24 };
        });
    }
}
