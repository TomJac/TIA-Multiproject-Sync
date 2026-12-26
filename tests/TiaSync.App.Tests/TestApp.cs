using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(TiaSync.App.Tests.TestAppBuilder))]

namespace TiaSync.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TiaSync.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
