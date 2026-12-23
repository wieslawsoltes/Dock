// Copyright (c) Wiesław Šoltés. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for details.
using System;
using System.Collections.Generic;
using System.Linq;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace Dock.Model.Adapters;

internal static class EnumerableExtensions
{
    public static IEnumerable<T> Flatten<T>(this IEnumerable<T> e, Func<T, IEnumerable<T>?> f)
    {
        var enumerable = e.ToList();
        return enumerable.SelectMany(c =>
        {
            var r = f(c);
            return r is null ? Enumerable.Empty<T>() : r.Flatten(f);
        }).Concat(enumerable);
    }
}

/// <summary>
/// Navigate adapter for the <see cref="IDock"/>.
/// </summary>
public class NavigateAdapter : INavigateAdapter
{
    private readonly Stack<IDockable> _back;
    private readonly Stack<IDockable> _forward;
    private readonly IDock _dock;

    /// <summary>
    /// Initializes new instance of the <see cref="NavigateAdapter"/> class.
    /// </summary>
    /// <param name="dock">The dock instance.</param>
    public NavigateAdapter(IDock dock)
    {
        _back = new Stack<IDockable>();
        _forward = new Stack<IDockable>();
        _dock = dock;
    }

    /// <inheritdoc/>
    public bool CanGoBack => _back.Count > 0;

    /// <inheritdoc/>
    public bool CanGoForward => _forward.Count > 0;

    /// <inheritdoc/>
    public void GoBack()
    {
        if (_back.Count > 0)
        {
            var root = _back.Pop();
            if (_dock.ActiveDockable is not null)
            {
                _forward.Push(_dock.ActiveDockable);
            }
            Navigate(root, false);
        }
    }

    /// <inheritdoc/>
    public void GoForward()
    {
        if (_forward.Count > 0)
        {
            var root = _forward.Pop();
            if (_dock.ActiveDockable is not null)
            {
                _back.Push(_dock.ActiveDockable);
            }
            Navigate(root, false);
        }
    }

    /// <inheritdoc/>
    public void Navigate(object? root, bool bSnapshot)
    {
        switch (root)
        {
            case null:
                ResetActiveDockable();
                ResetBack();
                break;
            case IDockable dockable:
                NavigateTo(dockable, bSnapshot);
                break;
            case string id:
                NavigateToUseVisible(id, bSnapshot);
                break;
            default:
                throw new ArgumentException($"Invalid root object type: {root.GetType()}");
        }
    }

    private void ResetActiveDockable()
    {
        if (_dock.ActiveDockable is IRootDock activeRootDock
            && activeRootDock.ExitWindows.CanExecute(null))
        {
            activeRootDock.ExitWindows.Execute(null);
        }

        _dock.ActiveDockable = null;
    }

    private void ResetBack()
    {
        if (_back.Count > 0)
        {
            _back.Clear();
        }

        if (_forward.Count > 0)
        {
            _forward.Clear();
        }
    }

    private void PushBack(IDockable dockable)
    {
        if (_forward.Count > 0)
            _forward.Clear();
        _back.Push(dockable);
    }

    private void NavigateTo(IDockable? dockable, bool bSnapshot)
    {
        if (_dock.ActiveDockable is IRootDock previousRootDock
            && previousRootDock.ExitWindows.CanExecute(null))
        {
            previousRootDock.ExitWindows.Execute(null);
        }

        if (dockable is not null && _dock.ActiveDockable != dockable)
        {
            if (_dock.ActiveDockable is not null && bSnapshot)
            {
                PushBack(_dock.ActiveDockable);
            }
            if (_dock.Factory is { } factory)
            {
                factory.SetActiveDockable(dockable);
            }
            else
            {
                _dock.ActiveDockable = dockable;
            }
        }

        if (dockable is IRootDock nextDock)
        {
            if (nextDock.ShowWindows.CanExecute(null))
            {
                nextDock.ShowWindows.Execute(null);
            }
        }
    }

    private void NavigateToUseVisible(string id, bool bSnapshot)
    {
        var result = _dock.VisibleDockables?.FirstOrDefault(v => v.Id == id);
        if (result is not null)
        {
            Navigate(result, bSnapshot);
        }
        else
        {
            NavigateToUseAllVisible(id, bSnapshot);
        }
    }

    private void NavigateToUseAllVisible(string id, bool bSnapshot)
    {
        var rootDockables = GetNavigateRootDockables();
        if (rootDockables.Count == 0)
        {
            return;
        }

        var visible = rootDockables.Flatten(v =>
        {
            return v switch
            {
                ISplitViewDock splitViewDock => GetSplitViewDockables(splitViewDock),
                IDock dock => dock.VisibleDockables,
                _ => null
            };
        });

        var result = visible.FirstOrDefault(v => v.Id == id);
        if (result is not null)
        {
            Navigate(result, bSnapshot);
        }
    }

    private List<IDockable> GetNavigateRootDockables()
    {
        var dockables = new List<IDockable>();

        if (_dock.VisibleDockables is { } visibleDockables)
        {
            dockables.AddRange(visibleDockables);
        }

        if (_dock is ISplitViewDock splitViewDock)
        {
            AddSplitViewDockables(dockables, splitViewDock);
        }

        return dockables;
    }

    private static IEnumerable<IDockable>? GetSplitViewDockables(ISplitViewDock splitViewDock)
    {
        var dockables = new List<IDockable>();

        if (splitViewDock.VisibleDockables is { } visibleDockables)
        {
            dockables.AddRange(visibleDockables);
        }

        AddSplitViewDockables(dockables, splitViewDock);

        return dockables.Count == 0 ? null : dockables;
    }

    private static void AddSplitViewDockables(List<IDockable> dockables, ISplitViewDock splitViewDock)
    {
        var paneDockable = splitViewDock.PaneDockable;
        if (paneDockable is not null && !dockables.Contains(paneDockable))
        {
            dockables.Add(paneDockable);
        }

        var contentDockable = splitViewDock.ContentDockable;
        if (contentDockable is not null &&
            !ReferenceEquals(contentDockable, paneDockable) &&
            !dockables.Contains(contentDockable))
        {
            dockables.Add(contentDockable);
        }
    }

    /// <inheritdoc/>
    public void ShowWindows()
    {
        if (_dock is IRootDock rootDock && rootDock.Windows is { })
        {
            foreach (var window in rootDock.Windows)
            {
                // RestoreDockable presents the window once it has content to display.
                if (window.Layout is { } layout && FactoryBase.HasOnlyHiddenContent(layout))
                {
                    continue;
                }

                window.Present(window.IsModal);
            }
        }
        if (_dock.ActiveDockable is IRootDock activeRootDockWindows)
        {
            if (activeRootDockWindows.ShowWindows.CanExecute(null))
            {
                activeRootDockWindows.ShowWindows.Execute(null);
            }
        }
    }

    /// <inheritdoc/>
    public void ExitWindows()
    {
        if (_dock is IRootDock rootDock && rootDock.Windows is { })
        {
            var windows = rootDock.Windows.ToList();
            foreach (var window in windows)
            {
                window.Save();
                window.Exit();
            }
        }
        if (_dock.ActiveDockable is IRootDock activeRootDockWindows)
        {
            if (activeRootDockWindows.ExitWindows.CanExecute(null))
            {
                activeRootDockWindows.ExitWindows.Execute(null);
            }
        }
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (_dock is IRootDock rootDock)
        {
            if (rootDock.ExitWindows.CanExecute(null))
            {
                rootDock.ExitWindows.Execute(null);
            }

            return;
        }

        if (_dock.Factory is { } factory && _dock.ActiveDockable is { } activeDockable)
        {
            factory.CloseDockable(activeDockable);
        }
    }
}
