using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NtfyDesktop.Features.Shell;

// NavigationView hosts every page inside an outer ScrollViewer that measures its content
// with infinite height. A page's own list / ScrollViewer therefore never gets a bounded
// height: it never scrolls itself, its virtualization stays dead, and the outer scroller
// (pixel-based, CanContentScroll="False") re-lays-out the whole realized content on every
// wheel notch or scrollbar move — that is the jank.
//
// `Fit` pins the page's root element to the outer viewport height, so the page's own
// scroller takes over and only the visible slice is measured.
internal static class PageViewport
{
    public static readonly DependencyProperty FitProperty = DependencyProperty.RegisterAttached(
        "Fit", typeof(bool), typeof(PageViewport), new PropertyMetadata(false, OnFitChanged));

    public static void SetFit(DependencyObject target, bool value) => target.SetValue(FitProperty, value);
    public static bool GetFit(DependencyObject target) => (bool)target.GetValue(FitProperty);

    private static readonly Dictionary<FrameworkElement, (ScrollViewer Outer, SizeChangedEventHandler Handler)> Hooks = new();

    private static void OnFitChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if ((bool)e.NewValue)
        {
            element.Loaded += OnLoaded;
            element.Unloaded += OnUnloaded;
        }
        else
        {
            element.Loaded -= OnLoaded;
            element.Unloaded -= OnUnloaded;
            Detach(element);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (Hooks.ContainsKey(element)) return;

        var outer = FindAncestor<ScrollViewer>(element);
        if (outer is null) return;

        SizeChangedEventHandler handler = (_, _) => Apply(element, outer);
        Hooks[element] = (outer, handler);
        outer.SizeChanged += handler;
        Apply(element, outer);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Detach((FrameworkElement)sender);

    private static void Detach(FrameworkElement element)
    {
        if (!Hooks.Remove(element, out var hook)) return;
        hook.Outer.SizeChanged -= hook.Handler;
        element.ClearValue(FrameworkElement.MaxHeightProperty);
    }

    private static void Apply(FrameworkElement element, ScrollViewer outer)
    {
        // ViewportHeight is 0 until the scroller has measured once.
        if (outer.ViewportHeight <= 0) return;
        var height = Math.Floor(outer.ViewportHeight);
        if (Math.Abs(element.MaxHeight - height) > 0.5) element.MaxHeight = height;
    }

    private static T? FindAncestor<T>(DependencyObject from) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(from); current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }
}
