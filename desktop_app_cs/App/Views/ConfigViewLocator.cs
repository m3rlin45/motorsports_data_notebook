using Avalonia.Controls;
using Avalonia.Controls.Templates;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App.Views;

public sealed class ConfigViewLocator : IDataTemplate
{
    public bool Match(object? data) => data is ChannelConfigViewModel;

    public Control? Build(object? param) => param switch
    {
        SuspensionConfigViewModel => new SuspensionConfigView(),
        RollGradientConfigViewModel => new RollGradientConfigView(),
        DriverConfigViewModel => new DriverConfigView(),
        TireGripConfigViewModel => new TireGripConfigView(),
        ChannelConfigViewModel => new ChannelEntriesView(),
        _ => null,
    };
}
