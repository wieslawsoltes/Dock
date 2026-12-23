using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Xunit;

namespace Dock.Avalonia.HeadlessTests;

/// <summary>
/// Tests hiding and restoring the content of floating windows.
/// </summary>
public class FactoryHideFloatingWindowTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void HideDockable_LastFloatingTool_ClosesHost_And_Restore_PresentsIt(bool managed)
    {
        var (factory, root, tools) = CreateLayout(managed, 1);
        var tool = tools[0];
        factory.FloatDockable(tool);
        var window = Assert.Single(root.Windows!);
        var toolDock = tool.Owner;
        var host = window.Host!;
        host.SetPosition(120, 80);
        host.SetSize(320, 240);
        var closed = 0;
        factory.WindowClosed += (_, _) => closed++;

        try
        {
            factory.HideDockable(tool);
            Dispatcher.UIThread.RunJobs();

            Assert.True(((IHostWindowCloseState)host).IsClosed);
            Assert.Null(window.Host);
            Assert.Empty(factory.HostWindows);
            Assert.Equal(1, closed);
            Assert.Same(window, Assert.Single(root.Windows!));
            Assert.Same(tool, Assert.Single(window.Layout!.HiddenDockables!));
            Assert.True(tool.DockingState.HasFlag(DockingWindowState.Hidden));

            Assert.Same(tool, factory.RestoreDockable(tool.Id));
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.Host!.IsTracked);
            Assert.NotSame(host, window.Host);
            Assert.Single(factory.HostWindows);
            Assert.Same(toolDock, tool.Owner);
            Assert.Empty(window.Layout!.HiddenDockables!);
            Assert.True(tool.DockingState.HasFlag(DockingWindowState.Floating));
            window.Host.GetPosition(out var x, out var y);
            window.Host.GetSize(out var width, out var height);
            Assert.Equal((120d, 80d, 320d, 240d), (x, y, width, height));
        }
        finally
        {
            factory.RemoveWindow(window);
        }
    }

    [AvaloniaFact]
    public void HideDockable_KeepsHost_Until_The_Last_Tool_Is_Hidden()
    {
        var (factory, root, tools) = CreateLayout(false, 2);
        factory.FloatAllDockables(tools[0]);
        var window = Assert.Single(root.Windows!);
        var host = window.Host;

        try
        {
            factory.HideDockable(tools[0]);
            Assert.Same(host, window.Host);
            Assert.True(host!.IsTracked);

            factory.HideDockable(tools[1]);
            Assert.Null(window.Host);

            factory.RestoreDockable(tools[0]);
            var restoredHost = window.Host;
            Assert.True(restoredHost!.IsTracked);

            factory.RestoreDockable(tools[1]);
            Assert.Same(restoredHost, window.Host);
            Assert.Same(tools[0].Owner, tools[1].Owner);
        }
        finally
        {
            factory.RemoveWindow(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void HideDockable_KeepsHost_When_Closing_Is_Canceled(bool managed)
    {
        var (factory, root, tools) = CreateLayout(managed, 1);
        factory.FloatDockable(tools[0]);
        var window = Assert.Single(root.Windows!);
        var host = window.Host;
        var cancel = true;
        factory.WindowClosing += (_, args) => args.Cancel = cancel;

        try
        {
            factory.HideDockable(tools[0]);
            Assert.Same(host, window.Host);
            Assert.True(host!.IsTracked);

            factory.RestoreDockable(tools[0]);
            Assert.Same(host, window.Host);
            Assert.Same(tools[0], Assert.Single(((IDock)tools[0].Owner!).VisibleDockables!));
        }
        finally
        {
            cancel = false;
            factory.RemoveWindow(window);
        }
    }

    [AvaloniaFact]
    public void HideDockable_KeepsHost_When_Empty_Dock_Is_Not_Collapsable()
    {
        var (factory, root, tools) = CreateLayout(false, 1);
        factory.FloatDockable(tools[0]);
        var window = Assert.Single(root.Windows!);
        ((IDock)tools[0].Owner!).IsCollapsable = false;

        try
        {
            factory.HideDockable(tools[0]);
            Assert.True(window.Host!.IsTracked);
        }
        finally
        {
            factory.RemoveWindow(window);
        }
    }

    [AvaloniaFact]
    public void ShowWindows_Skips_Hidden_Window_Until_Restore()
    {
        var (factory, root, tools) = CreateLayout(false, 1);
        factory.FloatDockable(tools[0]);
        var window = Assert.Single(root.Windows!);

        try
        {
            factory.HideDockable(tools[0]);
            // Reinitializing gives the window an unpresented host, as loading a layout does.
            factory.InitLayout(root);
            Assert.False(window.Host!.IsTracked);

            factory.RestoreDockable(tools[0]);
            Assert.True(window.Host!.IsTracked);
        }
        finally
        {
            factory.RemoveWindow(window);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closing_Host_With_HideToolsOnClose_Still_Removes_Window(bool managed)
    {
        var (factory, root, tools) = CreateLayout(managed, 1);
        factory.HideToolsOnClose = true;
        factory.FloatDockable(tools[0]);
        var window = Assert.Single(root.Windows!);
        var closed = 0;
        factory.WindowClosed += (_, _) => closed++;

        window.Host!.Exit();
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(root.Windows!);
        Assert.Empty(factory.HostWindows);
        Assert.Equal(1, closed);
    }

    private static (Factory Factory, RootDock Root, Tool[] Tools) CreateLayout(bool managed, int toolCount)
    {
        var factory = new Factory
        {
            DefaultHostWindowLocator = () => managed ? new ManagedHostWindow() : new HostWindow()
        };
        var tools = Enumerable.Range(1, toolCount)
            .Select(i => new Tool { Id = $"Tool{i}", Title = $"Tool{i}" })
            .ToArray();
        var toolDock = new ToolDock { VisibleDockables = factory.CreateList<IDockable>(tools) };
        var documentDock = new DocumentDock
        {
            VisibleDockables = factory.CreateList<IDockable>(new Document { Id = "Document" })
        };
        var root = new RootDock { VisibleDockables = factory.CreateList<IDockable>(toolDock, documentDock) };
        factory.DockControls.Add(new MockDockControl { Layout = root });
        factory.InitLayout(root);
        return (factory, root, tools);
    }
}
