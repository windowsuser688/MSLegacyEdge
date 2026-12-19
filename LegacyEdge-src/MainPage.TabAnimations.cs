using LegacyEdge.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace LegacyEdge
{
    // Tab strip tweening. RebuildTabs() recreates every header from scratch, so
    // the animation state lives here, keyed by BrowserTab, and is re-applied to
    // whichever Border currently represents the tab. A rebuild in the middle of
    // a tween (title or favicon updates do this constantly while a page loads)
    // simply retargets it instead of snapping.
    //
    // New tab : width grows from 0 while the header rises from below the strip
    //           and fades in, using the Fluent "decelerate" curve that the
    //           system flyouts use (cubic-bezier 0.1, 0.9, 0.2, 1).
    // Resize  : when the tab count or pin state changes, every header eases
    //           from its old width to the new one.
    // Close   : a ghost of the closed tab collapses to zero width so neighbours
    //           and the new-tab button slide over instead of jumping.
    public sealed partial class MainPage
    {
        private const double TabSlideDistance = 40d;
        private const double TabSlideDurationMs = 367d;
        private const double TabResizeDurationMs = 250d;
        private const double TabCloseDurationMs = 200d;

        private sealed class TabTween
        {
            public double WidthFrom;
            public double WidthTo;
            public double WidthStartMs;
            public double WidthDurationMs;
            public bool Sliding;
            public double SlideStartMs;
            public double Width;
            public double OffsetY;
            public double Opacity = 1d;
            public bool Done;
        }

        private sealed class TabCloseGhost
        {
            public Border Element;
            public int Index;
            public double WidthFrom;
            public double StartMs;
            public double Width;
            public bool Done;
        }

        private readonly Dictionary<BrowserTab, TabTween> _tabTweens = new Dictionary<BrowserTab, TabTween>();
        private readonly Dictionary<BrowserTab, double> _tabTargetWidths = new Dictionary<BrowserTab, double>();
        private readonly List<TabCloseGhost> _tabCloseGhosts = new List<TabCloseGhost>();
        private readonly Stopwatch _tabTweenClock = Stopwatch.StartNew();
        private TabCloseGhost _pendingTabCloseGhost;
        private bool _tabTweenRenderingHooked;
        private bool _tabAnimationsArmed;
        private double _tabStripAvailableWidth = double.PositiveInfinity;
        private UISettings _animationSettings;

        private double TabTweenNow => _tabTweenClock.Elapsed.TotalMilliseconds;

        private bool SystemAnimationsEnabled
        {
            get
            {
                try
                {
                    if (_animationSettings == null) _animationSettings = new UISettings();
                    return _animationSettings.AnimationsEnabled;
                }
                catch
                {
                    return true;
                }
            }
        }

        private void ArmTabAnimationsAfterStartup()
        {
            // Session restore creates its tabs synchronously inside Page_Loaded;
            // only tabs opened after that should animate in.
            try
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => _tabAnimationsArmed = true);
            }
            catch
            {
                _tabAnimationsArmed = true;
            }
        }

        private bool CanAnimateTabs(bool fromResize)
        {
            return _initialized && _tabAnimationsArmed && !fromResize && !_pageUnloadPending &&
                _tabDragPointer == null && !_tabDragActive && SystemAnimationsEnabled;
        }

        // Called by RebuildTabs after it has cleared the panel.
        private bool BeginTabRebuildTweens(bool fromResize)
        {
            foreach (var stale in _tabTweens.Keys.Where(tab => !_tabs.Contains(tab)).ToList())
                _tabTweens.Remove(stale);

            var animate = CanAnimateTabs(fromResize);
            if (!animate)
            {
                _tabTweens.Clear();
                _tabCloseGhosts.Clear();
                _pendingTabCloseGhost = null;
                StopTabTweenLoop();
            }
            return animate;
        }

        private void ApplyTabTweenOnBuild(BrowserTab tab, Border header, double targetWidth, bool animate)
        {
            if (!animate)
            {
                header.Width = targetWidth;
                return;
            }

            var now = TabTweenNow;
            var known = _tabTargetWidths.TryGetValue(tab, out double previousTarget);
            _tabTweens.TryGetValue(tab, out TabTween tween);

            if (tween != null)
            {
                SampleTabTween(tween, now);
                if (Math.Abs(tween.WidthTo - targetWidth) > 0.5)
                {
                    tween.WidthFrom = tween.Width;
                    tween.WidthTo = targetWidth;
                    tween.WidthStartMs = now;
                    tween.WidthDurationMs = TabResizeDurationMs;
                    tween.Done = false;
                }
            }
            else if (!known && _tabTargetWidths.Count > 0)
            {
                tween = new TabTween
                {
                    WidthFrom = 0,
                    WidthTo = targetWidth,
                    WidthStartMs = now,
                    WidthDurationMs = TabSlideDurationMs,
                    Sliding = true,
                    SlideStartMs = now
                };
                _tabTweens[tab] = tween;
            }
            else if (known && Math.Abs(previousTarget - targetWidth) > 0.5)
            {
                tween = new TabTween
                {
                    WidthFrom = previousTarget,
                    WidthTo = targetWidth,
                    WidthStartMs = now,
                    WidthDurationMs = TabResizeDurationMs
                };
                _tabTweens[tab] = tween;
            }

            if (tween == null)
            {
                header.Width = targetWidth;
                return;
            }

            SampleTabTween(tween, now);
            ApplyTabTweenVisual(tab, header, tween);
        }

        // Called by RebuildTabs once every header is in the panel.
        private void CompleteTabRebuildTweens(bool animate)
        {
            _tabTargetWidths.Clear();
            foreach (var pair in _tabHeaders)
                _tabTargetWidths[pair.Key] = pair.Key.IsPinned ? 48 : (_tabTweens.TryGetValue(pair.Key, out TabTween tween) ? tween.WidthTo : pair.Value.Width);

            if (animate && _pendingTabCloseGhost != null)
            {
                _pendingTabCloseGhost.StartMs = TabTweenNow;
                _tabCloseGhosts.Add(_pendingTabCloseGhost);
            }
            _pendingTabCloseGhost = null;

            // Clear() dropped any ghosts that were still collapsing; put them back.
            foreach (var ghost in _tabCloseGhosts.OrderBy(item => item.Index))
            {
                if (TabsPanel.Children.Contains(ghost.Element)) continue;
                TabsPanel.Children.Insert(Math.Max(0, Math.Min(ghost.Index, TabsPanel.Children.Count)), ghost.Element);
            }

            UpdateTabStripWidth();
            if (_tabTweens.Count > 0 || _tabCloseGhosts.Count > 0) EnsureTabTweenLoop();
        }

        private void CaptureTabCloseGhost(BrowserTab tab, int index)
        {
            _pendingTabCloseGhost = null;
            if (!CanAnimateTabs(false) || !_tabHeaders.TryGetValue(tab, out Border header)) return;

            var width = header.Width;
            if (double.IsNaN(width) || width <= 0) width = header.ActualWidth;
            if (width <= 0) return;

            var background = (header.Background as SolidColorBrush)?.Color ?? Colors.Transparent;
            var border = (header.BorderBrush as SolidColorBrush)?.Color ?? Colors.Transparent;
            _pendingTabCloseGhost = new TabCloseGhost
            {
                Index = index,
                WidthFrom = width,
                Width = width,
                Element = new Border
                {
                    Width = width,
                    Height = 40,
                    Background = new SolidColorBrush(background),
                    BorderBrush = new SolidColorBrush(border),
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    IsHitTestVisible = false
                }
            };
        }

        private void SampleTabTween(TabTween tween, double now)
        {
            var widthProgress = tween.WidthDurationMs <= 0 ? 1d : Math.Min(1d, Math.Max(0d, (now - tween.WidthStartMs) / tween.WidthDurationMs));
            tween.Width = tween.WidthFrom + ((tween.WidthTo - tween.WidthFrom) * Decelerate(widthProgress));
            var done = widthProgress >= 1d;

            if (tween.Sliding)
            {
                var slideProgress = Math.Min(1d, Math.Max(0d, (now - tween.SlideStartMs) / TabSlideDurationMs));
                var eased = Decelerate(slideProgress);
                tween.OffsetY = TabSlideDistance * (1d - eased);
                tween.Opacity = eased;
                if (slideProgress >= 1d)
                {
                    tween.Sliding = false;
                    tween.OffsetY = 0;
                    tween.Opacity = 1;
                }
                else
                {
                    done = false;
                }
            }

            tween.Done = done;
        }

        private void ApplyTabTweenVisual(BrowserTab tab, Border header, TabTween tween)
        {
            header.Width = Math.Max(0, tween.Width);

            // A tab that is being dragged owns its own transform and opacity.
            if (_tabDragActive && ReferenceEquals(tab, _tabDragTab)) return;

            if (tween.Sliding || Math.Abs(tween.OffsetY) > 0.01)
            {
                var translate = header.RenderTransform as TranslateTransform;
                if (translate == null || ReferenceEquals(translate, _tabDragTransform))
                {
                    translate = new TranslateTransform();
                    header.RenderTransform = translate;
                }
                translate.Y = tween.OffsetY;
                header.Opacity = tween.Opacity;
                // While the header is narrower than its icon/close columns the
                // content would spill over the neighbours; clip it to the box.
                header.Clip = new RectangleGeometry { Rect = new Rect(0, 0, Math.Max(0, tween.Width), 40) };
            }
            else
            {
                ClearTabTweenVisual(header);
            }
        }

        private void ClearTabTweenVisual(Border header)
        {
            if (header == null || (_tabDragActive && ReferenceEquals(header, _tabDragHeader))) return;
            if (header.RenderTransform is TranslateTransform translate && !ReferenceEquals(translate, _tabDragTransform))
                header.RenderTransform = null;
            header.Opacity = 1;
            header.Clip = null;
        }

        private void UpdateTabStripWidth()
        {
            if (TabsScroller == null) return;
            double content = 0;
            foreach (var tab in _tabs)
            {
                if (!_tabHeaders.TryGetValue(tab, out Border header)) continue;
                var width = header.Width;
                if (!double.IsNaN(width)) content += Math.Max(0, width);
            }
            foreach (var ghost in _tabCloseGhosts) content += Math.Max(0, ghost.Width);
            var available = double.IsNaN(_tabStripAvailableWidth) ? content : _tabStripAvailableWidth;
            TabsScroller.Width = Math.Max(0, Math.Min(available, content));
        }

        private void EnsureTabTweenLoop()
        {
            if (_tabTweenRenderingHooked) return;
            CompositionTarget.Rendering += TabTween_Rendering;
            _tabTweenRenderingHooked = true;
        }

        private void StopTabTweenLoop()
        {
            if (!_tabTweenRenderingHooked) return;
            CompositionTarget.Rendering -= TabTween_Rendering;
            _tabTweenRenderingHooked = false;
        }

        private void TabTween_Rendering(object sender, object args)
        {
            if (!_initialized || _pageUnloadPending || TabsPanel == null)
            {
                FinishTabTweens();
                return;
            }

            var now = TabTweenNow;
            foreach (var pair in _tabTweens.ToList())
            {
                var tween = pair.Value;
                SampleTabTween(tween, now);
                _tabHeaders.TryGetValue(pair.Key, out Border header);
                if (header != null) ApplyTabTweenVisual(pair.Key, header, tween);
                if (tween.Done || header == null)
                {
                    _tabTweens.Remove(pair.Key);
                    if (header != null)
                    {
                        header.Width = tween.WidthTo;
                        ClearTabTweenVisual(header);
                    }
                }
            }

            foreach (var ghost in _tabCloseGhosts.ToList())
            {
                var progress = Math.Min(1d, Math.Max(0d, (now - ghost.StartMs) / TabCloseDurationMs));
                var eased = Decelerate(progress);
                ghost.Width = ghost.WidthFrom * (1d - eased);
                ghost.Element.Width = ghost.Width;
                ghost.Element.Opacity = 1d - eased;
                if (progress >= 1d)
                {
                    TabsPanel.Children.Remove(ghost.Element);
                    _tabCloseGhosts.Remove(ghost);
                }
            }

            UpdateTabStripWidth();
            if (_tabTweens.Count == 0 && _tabCloseGhosts.Count == 0) StopTabTweenLoop();
        }

        // Jump every running tween to its end state (drag start, unload).
        private void FinishTabTweens()
        {
            foreach (var pair in _tabTweens)
            {
                if (!_tabHeaders.TryGetValue(pair.Key, out Border header)) continue;
                header.Width = pair.Value.WidthTo;
                ClearTabTweenVisual(header);
            }
            _tabTweens.Clear();

            if (TabsPanel != null)
            {
                foreach (var ghost in _tabCloseGhosts) TabsPanel.Children.Remove(ghost.Element);
            }
            _tabCloseGhosts.Clear();
            _pendingTabCloseGhost = null;
            StopTabTweenLoop();
            UpdateTabStripWidth();
        }

        // CSS/Fluent cubic-bezier(0.1, 0.9, 0.2, 1.0): fast start, long soft landing.
        private static double Decelerate(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            const double x1 = 0.1, y1 = 0.9, x2 = 0.2, y2 = 1.0;
            double low = 0, high = 1, u = t;
            for (var i = 0; i < 24; i++)
            {
                u = (low + high) / 2;
                if (CubicBezierAxis(u, x1, x2) < t) low = u;
                else high = u;
            }
            return CubicBezierAxis(u, y1, y2);
        }

        private static double CubicBezierAxis(double u, double p1, double p2)
        {
            var v = 1 - u;
            return (3 * v * v * u * p1) + (3 * v * u * u * p2) + (u * u * u);
        }
    }
}
