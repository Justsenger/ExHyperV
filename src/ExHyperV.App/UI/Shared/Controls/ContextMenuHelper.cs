using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;

namespace ExHyperV.App.UI.Shared.Controls;

/// <summary>统一右键上下文菜单弹出策略，规避 WinUI 3 在静止指针正下方新开 Popup 导致的光标异常。</summary>
internal static class ContextMenuHelper
{
    internal static MenuFlyout CreateMenu() => new() { ShouldConstrainToRootBounds = true };

    internal static InputCursor CreateArrowCursor() => InputSystemCursor.Create(InputSystemCursorShape.Arrow);

    internal static void ShowAtPointer(MenuFlyout menu, FrameworkElement target, Point position)
    {
        menu.ShouldConstrainToRootBounds = true;
        menu.ShowAt(target, new FlyoutShowOptions
        {
            Position = new Point(position.X + 4, position.Y + 4),
            ExclusionRect = new Rect(position.X - 2, position.Y - 2, 4, 4)
        });
    }
}
