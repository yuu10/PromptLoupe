using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace PromptLoupe;

/// <summary>
/// ほかのアプリを使っているあいだは、ツールチップを出さない。
/// Avalonia のツールチップは、ウィンドウが非アクティブでもポインターが乗れば開き、別のアプリに切り替えても閉じない。
/// 別のウィンドウ(ポップアップ)なので、そのままだと使用中のアプリの上に重なる。
/// 右クリックメニューやドロップダウンは、非アクティブになると Avalonia が閉じるので、ここでは扱わない。
/// </summary>
static class ToolTipGuard
{
    static Control? openOwner; // 最後にツールチップを開いたコントロール(同時に開くのは 1 つだけ。もう閉じていることもある)

    /// <summary>すべてのウィンドウに効かせる。起動時に 1 回だけ呼ぶ。</summary>
    public static void Install(IClassicDesktopStyleApplicationLifetime desktop)
    {
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((c, e) =>
        {
            if (desktop.Windows.Any(w => w.IsActive)) openOwner = c;
            else e.Cancel = true;
        });
        WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>((_, e) =>
        {
            if (e.NewValue is not false || openOwner is not { } owner) return;
            openOwner = null;
            ToolTip.SetIsOpen(owner, false);
        });
    }
}
