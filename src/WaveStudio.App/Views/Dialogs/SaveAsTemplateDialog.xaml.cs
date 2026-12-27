using System.Windows;

namespace WaveStudio.App.Views.Dialogs;

public partial class SaveAsTemplateDialog : Window
{
    public SaveAsTemplateDialog()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            TemplateNameBox.Focus();
            TemplateNameBox.SelectAll();
        };
    }
}
