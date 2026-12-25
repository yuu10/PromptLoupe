using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace PromptLoupe;

// 全画面表示(F11 で切り替え、Esc で戻る)。メニュー・パネル・ステータスバーを隠して、画像だけを画面いっぱいに出す。
// Avalonia には全画面の状態(WindowState.FullScreen)があるので、WPF 版のような枠の付け外しはしない。
public partial class MainWindow
{
    bool isFullscreen;
    WindowState prevState;
    IBrush? prevViewportBackground;

    void Fullscreen_Click(object? sender, RoutedEventArgs e) => ToggleFullscreen();

    void ToggleFullscreen()
    {
        if (!isFullscreen) EnterFullscreen();
        else ExitFullscreen();
    }

    void EnterFullscreen()
    {
        prevState = WindowState;
        KeepPaneWidth(leftPane);
        KeepPaneWidth(rightPane);
        leftPane.Open = rightPane.Open = false;
        prevViewportBackground = Viewport.Background;
        isFullscreen = true;

        MainMenu.IsVisible = PathRow.IsVisible = FilterRow.IsVisible = StatusBar.IsVisible = false;
        Viewport.Background = Brushes.Black;
        FullscreenButton.Content = "全画面を終了";
        InfoPanelButton.IsVisible = false;

        WindowState = WindowState.FullScreen;
        ApplyPanes(); // 左右のパネルを隠す
    }

    void ExitFullscreen()
    {
        isFullscreen = false;
        WindowState = prevState == WindowState.FullScreen ? WindowState.Normal : prevState;

        MainMenu.IsVisible = FilterRow.IsVisible = StatusBar.IsVisible = true;
        PathRow.IsVisible = settings.ShowPathBar;
        Viewport.Background = prevViewportBackground;
        FullscreenButton.Content = "全画面";
        InfoPanelButton.IsVisible = true;
        ApplyPanes(); // ピン止めか自動格納かに合わせて戻す
    }
}
