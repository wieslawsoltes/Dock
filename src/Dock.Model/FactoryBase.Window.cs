// Copyright (c) Wiesław Šoltés. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for details.
using Dock.Model.Controls;
using Dock.Model.Core;
using System.Collections.Generic;
using System.Linq;

namespace Dock.Model;

/// <summary>
/// Factory base class.
/// </summary>
public abstract partial class FactoryBase
{
    private readonly HashSet<IDockWindow> _hidingWindows = new();

    /// <summary>
    /// Resolves the root dock that should own floating window registrations.
    /// </summary>
    /// <param name="rootDock">The root where the floating operation originated.</param>
    /// <returns>The top-level workspace root dock.</returns>
    protected virtual IRootDock ResolveWindowCollectionRoot(IRootDock rootDock)
    {
        var current = rootDock;
        var visited = new HashSet<IRootDock> { current };

        while (current.Window?.Owner is IRootDock parentRoot)
        {
            if (!visited.Add(parentRoot))
            {
                break;
            }

            current = parentRoot;
        }

        return current;
    }

    /// <inheritdoc/>
    public virtual void AddWindow(IRootDock rootDock, IDockWindow window)
    {
        rootDock.Windows ??= CreateList<IDockWindow>();
        rootDock.Windows.Add(window);
        InitializeAddedWindow(rootDock, window);
    }

    /// <inheritdoc/>
    public virtual void InsertWindow(IRootDock rootDock, IDockWindow window, int index)
    {
        if (index >= 0)
        {
            rootDock.Windows ??= CreateList<IDockWindow>();
            rootDock.Windows.Insert(index, window);
            InitializeAddedWindow(rootDock, window);
        }
    }

    private void InitializeAddedWindow(IRootDock rootDock, IDockWindow window)
    {
        // Collection and factory callbacks can cancel registration or transfer
        // the window to another root before initialization creates its host.
        if (rootDock.Windows?.Contains(window) != true)
        {
            return;
        }

        OnWindowAdded(window);
        if (rootDock.Windows?.Contains(window) == true)
        {
            InitDockWindow(window, rootDock);
        }
    }

    /// <inheritdoc/>
    public virtual void RemoveWindow(IDockWindow window)
    {
        if (window.Owner is IRootDock rootDock)
        {
            var layout = window.Layout;
            window.Exit();
            if (!ReferenceEquals(window.Owner, rootDock) ||
                window.Host is IHostWindowCloseState { IsClosed: false })
            {
                return;
            }
            rootDock.Windows?.Remove(window);
            OnWindowRemoved(window);

            if (layout is not null && ReferenceEquals(layout.Window, window))
            {
                layout.Window = null;
            }

            window.ParentWindow = null;
            window.Owner = null;
            window.Factory = null;
            window.Layout = null;
        }
    }

    /// <inheritdoc/>
    public virtual void CloseWindow(IDockWindow window)
    {
        // Only the host is closing. The empty layout is needed to restore its hidden content.
        if (_hidingWindows.Contains(window))
        {
            return;
        }

        if (window.Layout is IDock layout)
        {
            void CloseDock(IDock dock)
            {
                if (dock.VisibleDockables is null)
                {
                    return;
                }

                foreach (var item in dock.VisibleDockables.ToList())
                {
                    if (item is IDock subDock)
                    {
                        CloseDock(subDock);
                    }

                    CloseDockable(item);
                }
            }

            CloseDock(layout);
        }
    }

    /// <summary>
    /// Determines whether the host of a floating window is closed while all of its content is hidden.
    /// </summary>
    /// <param name="window">The floating window whose content is hidden or being restored.</param>
    /// <returns>
    /// True to close the host when the last dockable is hidden and present it again on restore;
    /// false when the derived factory manages the visibility of the host itself.
    /// </returns>
    protected virtual bool ShouldCloseHostWhenHidden(IDockWindow window) => true;

    /// <summary>
    /// Determines whether a layout has hidden dockables and nothing left to display.
    /// </summary>
    internal static bool HasOnlyHiddenContent(IRootDock rootDock)
    {
        return rootDock.IsEmpty
               && rootDock.HiddenDockables is { Count: > 0 }
               && rootDock.LeftPinnedDockables is not { Count: > 0 }
               && rootDock.RightPinnedDockables is not { Count: > 0 }
               && rootDock.TopPinnedDockables is not { Count: > 0 }
               && rootDock.BottomPinnedDockables is not { Count: > 0 };
    }

    private void CloseHiddenWindowHost(IRootDock rootDock)
    {
        if (rootDock.Window is not { Owner: IRootDock, Host: { } host } window
            || host is IHostWindowCloseState { IsClosed: true }
            || !HasOnlyHiddenContent(rootDock)
            || !ShouldCloseHostWhenHidden(window)
            || !_hidingWindows.Add(window))
        {
            return;
        }

        try
        {
            window.Exit();
        }
        finally
        {
            _hidingWindows.Remove(window);
        }
    }

    private void PresentRestoredWindow(IRootDock rootDock)
    {
        if (rootDock is { IsEmpty: false, Window: { Owner: IRootDock } window }
            && window.Host is not { IsTracked: true }
            && ShouldCloseHostWhenHidden(window))
        {
            window.Present(window.IsModal);
        }
    }
}
