using LegacyEdge.Models;
using System.Collections.Generic;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace LegacyEdge
{
    // Tab strip animation uses the stock XAML theme transitions declared on
    // TabsPanel.ChildrenTransitions in MainPage.xaml: EntranceThemeTransition
    // (new tabs rise into the strip) and RepositionThemeTransition (neighbours
    // glide when a tab opens, closes, pins or moves). They are the same system
    // animations used by flyouts and other built-in controls, so they follow
    // the Windows timing/easing and the "Show animations" setting.
    //
    // Those transitions fire whenever an element is added to or removed from
    // the panel, so each tab keeps one header Border for its whole lifetime
    // and RebuildTabs only refreshes its contents. The panel is then synced
    // with the minimum number of inserts/removes.
    public sealed partial class MainPage
    {
        private readonly Dictionary<BrowserTab, Border> _tabHeaderCache = new Dictionary<BrowserTab, Border>();

        private Border CreateTabHeaderShell(BrowserTab tab)
        {
            var header = new Border { Height = 40, Tag = tab };
            header.Tapped += TabHeader_Tapped;
            header.PointerPressed += TabHeader_PointerPressed;
            header.PointerMoved += TabHeader_PointerMoved;
            header.PointerReleased += TabHeader_PointerReleased;
            header.PointerCanceled += TabHeader_PointerCanceled;
            header.PointerCaptureLost += TabHeader_PointerCaptureLost;
            header.PointerEntered += TabHeader_PointerEntered;
            header.PointerExited += TabHeader_PointerExited;
            return header;
        }

        private void TabHeader_PointerEntered(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs args)
        {
            var element = (FrameworkElement)sender;
            if (element.Tag == _currentTab || (_tabDragActive && element.Tag == _tabDragTab)) return;
            var hoveredTab = element.Tag as BrowserTab;
            var hoveredColor = hoveredTab?.IsPrivate == true && !IsDarkTheme
                ? Color.FromArgb(255, 103, 72, 123)
                : (IsDarkTheme ? Color.FromArgb(255, 51, 51, 51) : Color.FromArgb(255, 218, 218, 218));
            ((Border)sender).Background = new SolidColorBrush(hoveredColor);
        }

        private void TabHeader_PointerExited(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs args)
        {
            var element = (FrameworkElement)sender;
            if (element.Tag == _currentTab || (_tabDragActive && element.Tag == _tabDragTab)) return;
            ((Border)sender).Background = new SolidColorBrush(Colors.Transparent);
        }

        private void SyncTabsPanelChildren(IList<Border> ordered)
        {
            var children = TabsPanel.Children;
            var wanted = new HashSet<UIElement>(ordered);

            // Closed tabs: removing them lets RepositionThemeTransition slide
            // the remaining tabs (and the new-tab button) over.
            for (var i = children.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(children[i])) children.RemoveAt(i);
            }

            for (var i = 0; i < ordered.Count; i++)
            {
                var header = ordered[i];
                if (i < children.Count && ReferenceEquals(children[i], header)) continue;
                var existing = children.IndexOf(header);
                if (existing >= 0) children.RemoveAt(existing);   // reordered tab
                children.Insert(i, header);                        // new or moved tab
            }
        }
    }
}
