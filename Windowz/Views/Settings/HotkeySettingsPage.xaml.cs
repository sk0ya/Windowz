using System.Windows.Controls;
using System.Windows.Input;
using WindowzTabManager.ViewModels;

namespace WindowzTabManager.Views.Settings;

public partial class HotkeySettingsPage : UserControl
{
    public HotkeySettingsPage(HotkeySettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        // 記録中のまま別の画面へ移るとホットキーが止まったままになるので、離れたら取り消す
        Unloaded += (_, _) => viewModel.CancelRecordingCommand.Execute(null);
    }

    private void HotkeyButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var vm = DataContext as HotkeySettingsViewModel;
        if (vm?.RecordingHotkey == null) return;

        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;

        vm.ApplyRecordedKey(modifiers, key);
    }
}
