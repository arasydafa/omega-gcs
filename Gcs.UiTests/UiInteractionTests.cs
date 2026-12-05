using System.Diagnostics;
using System.IO;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Gcs.UiTests;

/// <summary>
/// Launches the real WinExe from the test output and drives the shell with UI Automation.
/// This is the closest thing to an operator smoke test that can run on a CI desktop.
/// </summary>
public sealed class UiInteractionTests
{
    [Fact]
    public void The_App_Launches_And_Switches_Workspaces()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "Omega Ground Control Station.exe");
        Assert.True(File.Exists(exe), $"App executable not found at {exe}.");

        using var automation = new UIA3Automation();
        using var app = Application.Launch(exe);

        try
        {
            Window window = Assert.IsType<Window>(
                app.GetMainWindow(automation, TimeSpan.FromSeconds(30)));
            Assert.Contains("Omega Ground Control Station", window.Title, StringComparison.OrdinalIgnoreCase);

            ClickButton(window, "ANALYZE");
            WaitForUi();

            Tab tab = window.FindFirstDescendant(cf => cf.ByControlType(ControlType.Tab))!.AsTab();
            tab.SelectTabItem("Sessions");
            WaitForUi();
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Flight logbook")));

            tab.SelectTabItem("Events");
            WaitForUi();
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Station events")));

            ClickButton(window, "CONFIG");
            WaitForUi();
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Station")));

            ClickButton(window, "OPERATE");
            WaitForUi();
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("FLIGHT READINESS")));
        }
        finally
        {
            try
            {
                app.Close();
            }
            catch
            {
                app.Kill();
            }
        }
    }

    private static void ClickButton(Window window, string name)
    {
        Button? button = window.FindFirstDescendant(cf => cf.ByName(name))?.AsButton();
        Assert.NotNull(button);
        button.Invoke();
    }

    private static void WaitForUi()
    {
        // WPF dispatches layout and bindings after the UIA invoke; a short settle is
        // enough for the workspace content to be constructed and exposed.
        Thread.Sleep(700);
    }
}
