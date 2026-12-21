using Avalonia.Controls;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App.Views;

public partial class UnsavedChangesDialog : Window
{
    public UnsavedChangesDialog()
    {
        InitializeComponent();
        DialogButtons.Arrange(Buttons);
        SaveButton.Click += (_, _) => Close(UnsavedChoice.Save);
        DiscardButton.Click += (_, _) => Close(UnsavedChoice.Discard);
        CancelButton.Click += (_, _) => Close(UnsavedChoice.Cancel);
    }

    public static async Task<UnsavedChoice> AskAsync(Control owner, string trackName)
    {
        if (TopLevel.GetTopLevel(owner) is not Window window)
        {
            return UnsavedChoice.Cancel;
        }

        var dialog = new UnsavedChangesDialog();
        dialog.Message.Text = $"Save changes to track “{trackName}”?";
        var choice = await dialog.ShowDialog<UnsavedChoice?>(window);
        return choice ?? UnsavedChoice.Cancel;
    }
}
