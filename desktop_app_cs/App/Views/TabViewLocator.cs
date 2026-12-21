using Avalonia.Controls;
using Avalonia.Controls.Templates;
using InfernoAnalyzer.App.Controls;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App.Views;

public sealed class TabViewLocator : IDataTemplate
{
    private readonly Dictionary<AnalysisTabViewModel, Control> _views = new();

    public bool Match(object? data) => data is AnalysisTabViewModel;

    public Control? Build(object? param)
    {
        if (param is not AnalysisTabViewModel tab)
        {
            return null;
        }

        if (!_views.TryGetValue(tab, out var view))
        {
            view = Create(tab);
            view.DataContext = tab;
            _views[tab] = view;
        }

        return view;
    }

    public Control? ViewOf(AnalysisTabViewModel tab) => _views.GetValueOrDefault(tab);

    private static Control Create(AnalysisTabViewModel tab) => tab switch
    {
        TimeDistanceViewModel => new TimeDistanceView(),
        SectorsViewModel => new SectorsView(),
        SuspensionViewModel => new SuspensionView(),
        DriverViewModel => new DriverView(),
        TireGripViewModel => new TireGripView(),
        RollGradientViewModel => new RollGradientView(),
        _ => new TextBlock { Text = tab.Header },
    };

    public void DisposeViews()
    {
        foreach (var view in _views.Values)
        {
            foreach (var host in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(view).OfType<ChartHost>().ToList())
            {
                host.Dispose();
            }
        }

        _views.Clear();
    }
}
