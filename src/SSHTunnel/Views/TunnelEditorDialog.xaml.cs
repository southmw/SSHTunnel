using SSHTunnel.ViewModels;
using Wpf.Ui.Controls;

namespace SSHTunnel.Views;

public partial class TunnelEditorDialog : ContentDialog
{
    public TunnelEditorDialog(ContentDialogHost host, TunnelEditorViewModel viewModel)
        : base(host)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
