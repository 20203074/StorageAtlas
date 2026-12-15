using System.Windows;
using System.Windows.Controls;

namespace StorageAtlas.Desktop.Controls;

/// <summary>
/// Pure WPF horizontal panel that arranges children proportionally according to their Weight attached property.
/// Used to render responsive stacked percentage bars without external chart libraries.
/// </summary>
public sealed class ProportionalBarPanel : Panel
{
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached(
        "Weight",
        typeof(double),
        typeof(ProportionalBarPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange | FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static double GetWeight(DependencyObject element) =>
        (double)element.GetValue(WeightProperty);

    public static void SetWeight(DependencyObject element, double value) =>
        element.SetValue(WeightProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxHeight = double.IsInfinity(availableSize.Height) ? 22.0 : availableSize.Height;
        double totalWeight = SumPositiveWeights();
        double widthBudget = double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width;

        foreach (UIElement child in InternalChildren)
        {
            double weight = Math.Max(0.0, GetWeight(child));
            double childWidth = totalWeight > 0.0 && widthBudget > 0.0
                ? widthBudget * (weight / totalWeight)
                : 0.0;
            child.Measure(new Size(childWidth, maxHeight));
        }

        double desiredWidth = double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width;
        return new Size(desiredWidth, maxHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double totalWeight = SumPositiveWeights();
        if (totalWeight <= 0.0 || finalSize.Width <= 0.0)
        {
            foreach (UIElement child in InternalChildren)
            {
                child.Arrange(new Rect(0, 0, 0, finalSize.Height));
            }

            return finalSize;
        }

        int lastPositiveIndex = -1;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            if (GetWeight(InternalChildren[i]) > 0.0)
            {
                lastPositiveIndex = i;
            }
        }

        double offsetX = 0.0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            double weight = Math.Max(0.0, GetWeight(child));

            if (weight <= 0.0)
            {
                child.Arrange(new Rect(offsetX, 0, 0, finalSize.Height));
                continue;
            }

            double segmentWidth = i == lastPositiveIndex
                ? Math.Max(0.0, finalSize.Width - offsetX)
                : Math.Max(0.0, finalSize.Width * (weight / totalWeight));

            child.Arrange(new Rect(offsetX, 0, segmentWidth, finalSize.Height));
            offsetX += segmentWidth;
        }

        return finalSize;
    }

    private double SumPositiveWeights()
    {
        double sum = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            double weight = GetWeight(child);
            if (weight > 0.0 && !double.IsNaN(weight) && !double.IsInfinity(weight))
            {
                sum += weight;
            }
        }

        return sum;
    }
}
