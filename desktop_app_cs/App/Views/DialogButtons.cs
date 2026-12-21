using Avalonia.Controls;

namespace InfernoAnalyzer.App.Views;

public static class DialogButtons
{
    public static void Arrange(Panel row)
    {
        if (OperatingSystem.IsWindows() || row.Children.Count < 2)
        {
            return;
        }

        var affirmative = row.Children[0];
        row.Children.RemoveAt(0);
        row.Children.Add(affirmative);
    }
}
