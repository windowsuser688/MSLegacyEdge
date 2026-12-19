using System;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace LegacyEdge.Controls
{
    /// <summary>
    /// A fixed-factor Viewbox. The child is measured and arranged in a logical
    /// (unscaled) space of availableSize / Scale and rendered with a matching
    /// ScaleTransform, so the host reports the scaled size to its parent and
    /// neighbouring rows reflow around the bigger or smaller chrome.
    /// </summary>
    public sealed class UiScaleHost : Panel
    {
        public static readonly DependencyProperty ScaleProperty = DependencyProperty.Register(
            nameof(Scale), typeof(double), typeof(UiScaleHost), new PropertyMetadata(1d, OnScaleChanged));

        public double Scale
        {
            get => (double)GetValue(ScaleProperty);
            set => SetValue(ScaleProperty, value);
        }

        private double EffectiveScale
        {
            get
            {
                var scale = Scale;
                return double.IsNaN(scale) || double.IsInfinity(scale) || scale < 0.25 ? 1d : scale;
            }
        }

        private static void OnScaleChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            var host = (UiScaleHost)sender;
            host.InvalidateMeasure();
            host.InvalidateArrange();
        }

        private static double Divide(double value, double scale) => double.IsInfinity(value) ? value : value / scale;

        protected override Size MeasureOverride(Size availableSize)
        {
            var scale = EffectiveScale;
            var logical = new Size(Divide(availableSize.Width, scale), Divide(availableSize.Height, scale));
            double width = 0, height = 0;
            foreach (var child in Children)
            {
                child.Measure(logical);
                width = Math.Max(width, child.DesiredSize.Width);
                height = Math.Max(height, child.DesiredSize.Height);
            }
            return new Size(width * scale, height * scale);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var scale = EffectiveScale;
            var logical = new Rect(0, 0, finalSize.Width / scale, finalSize.Height / scale);
            foreach (var child in Children)
            {
                var transform = child.RenderTransform as ScaleTransform;
                if (transform == null)
                {
                    transform = new ScaleTransform();
                    child.RenderTransform = transform;
                }
                transform.CenterX = 0;
                transform.CenterY = 0;
                transform.ScaleX = scale;
                transform.ScaleY = scale;
                child.Arrange(logical);
            }
            return finalSize;
        }
    }
}
