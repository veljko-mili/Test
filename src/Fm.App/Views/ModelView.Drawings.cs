using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Fm.Ifc;

namespace Fm.App.Views;

public partial class ModelView
{
    private string? PlanLevel => PlanViewButton.IsChecked == true ? PlanLevelBox.SelectedItem as string : null;

    private void InitDrawings() { }
    private void ReloadDrawings() { }
    private void ClearDrawingScene() { }
    private bool DrawingMouseDown(MouseButtonEventArgs e) => false;
    private void Viewport_MouseMove(object sender, MouseEventArgs e) { }
    private void Drawings_Click(object sender, RoutedEventArgs e) { }

    private void FillPlanLevels(IfcModel model)
    {
        PlanLevelBox.ItemsSource = model.Tree.Select(s => s.Name).ToList();
        PlanLevelBox.SelectedIndex = model.Tree.Count > 0 ? 0 : -1;
    }

    private void PlanView_Changed(object sender, RoutedEventArgs e) { }
    private void PlanLevel_Changed(object sender, SelectionChangedEventArgs e) { }
}
