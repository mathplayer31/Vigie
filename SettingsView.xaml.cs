using System.Windows;
using System.Windows.Controls;

namespace Vigie;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        AdminSwitch.IsChecked = AutoElevate.IsOn;
        ReplaceSwitch.IsChecked = TaskManagerSwap.IsReplaced;
        AdminSwitch.IsEnabled = ReplaceSwitch.IsEnabled = Sampler.IsAdmin;
        AdminHint.Visibility = Sampler.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        InstallPath.Text = $"Les deux options utilisent une copie fixe de Vigie, mise à jour à chaque lancement d'une version plus récente : {TaskManagerSwap.Installed}. L'exe d'origine peut donc être déplacé ou supprimé.";
    }

    void Admin_Click(object sender, RoutedEventArgs e) => Toggle(AdminSwitch, AutoElevate.Set);

    void Replace_Click(object sender, RoutedEventArgs e) => Toggle(ReplaceSwitch, TaskManagerSwap.Set);

    /// <summary>Applique l'interrupteur ; en cas d'échec, le remet comme avant et affiche la raison.</summary>
    static async void Toggle(Wpf.Ui.Controls.ToggleSwitch s, Action<bool> set)
    {
        bool on = s.IsChecked == true;
        try { set(on); }
        catch (Exception ex)
        {
            s.IsChecked = !on;
            await new Wpf.Ui.Controls.MessageBox { Title = "Impossible de modifier", Content = ex.Message, CloseButtonText = "OK" }.ShowDialogAsync();
        }
    }
}
