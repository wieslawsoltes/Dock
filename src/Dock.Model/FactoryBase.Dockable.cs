// Copyright (c) Wiesław Šoltés. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for details.
using System.Collections.Generic;
using System.Linq;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace Dock.Model;

/// <summary>
/// Factory base class.
/// </summary>
public abstract partial class FactoryBase
{
    private const double DefaultFloatingWidth = 300;
    private const double DefaultFloatingHeight = 400;
    private const double MinimumTrackedFloatingSize = 16;

    /// <inheritdoc/>
    public virtual void AddDockable(IDock dock, IDockable dockable)
    {
        InitDockable(dockable, dock);
        dock.VisibleDockables ??= CreateList<IDockable>();
        AddVisibleDockable(dock, dockable);
        OnDockableAdded(dockable);
    }

    /// <inheritdoc/>
    public virtual void InsertDockable(IDock dock, IDockable dockable, int index)
    {
        if (index >= 0)
        {
            InitDockable(dockable, dock);
            dock.VisibleDockables ??= CreateList<IDockable>();
            InsertVisibleDockable(dock, index, dockable);
            OnDockableAdded(dockable);
        }
    }

    /// <inheritdoc/>
    public virtual void RemoveDockable(IDockable dockable, bool collapse)
    {
        // Removal owns its eligibility checks. Unpinning here is lifecycle
        // cleanup, so a disabled pin command must not leave a removed item in
        // the root's pinned list.
        if (IsDockablePinned(dockable))
        {
            PinDockableCore(dockable);
        }

        if (dockable.Owner is IRootDock hiddenRoot && hiddenRoot.HiddenDockables?.Remove(dockable) == true)
        {
            OnDockableRemoved(dockable);
            if (ReferenceEquals(hiddenRoot.FocusedDockable, dockable))
            {
                SetFocusedDockable(hiddenRoot, hiddenRoot.ActiveDockable);
            }
            return;
        }

        if (dockable.Owner is not IDock dock || dock.VisibleDockables is null)
        {
            return;
        }

        var index = dock.VisibleDockables.IndexOf(dockable);
        if (index < 0)
        {
            if (FindRoot(dockable, x => x.IsFocusableRoot) is { } root &&
                ReferenceEquals(root.FocusedDockable, dockable))
            {
                SetFocusedDockable(dock, dock.ActiveDockable);
            }
            return;
        }

        var wasActive = dock.ActiveDockable == dockable;

        RemoveVisibleDockable(dock, dockable);
        OnDockableRemoved(dockable);

        if (wasActive)
        {
            dock.ActiveDockable = GetActiveDockableAfterRemoval(dock, dockable, index);
        }

        if (FindRoot(dockable, x => x.IsFocusableRoot) is { } rootDock &&
            ReferenceEquals(rootDock.FocusedDockable, dockable))
        {
            SetFocusedDockable(dock, dock.ActiveDockable);
        }

        // Clean up orphaned splitters
        CleanupOrphanedSplitters(dock);

        if (collapse)
        {
            CollapseDock(dock);
        }
    }

    /// <summary>Selects the replacement after an active dockable has been removed.</summary>
    /// <param name="dock">The source dock, with the removed item already absent.</param>
    /// <param name="removedDockable">The item that was removed.</param>
    /// <param name="removedIndex">The item's index before removal.</param>
    /// <returns>A remaining non-splitter child, or null to leave the dock unselected.</returns>
    protected virtual IDockable? GetActiveDockableAfterRemoval(IDock dock, IDockable removedDockable, int removedIndex)
    {
        if (dock.VisibleDockables is not { Count: > 0 } children) return null;
        IDockable next = children[removedIndex > 0 ? removedIndex - 1 : 0];
        return next is ISplitter ? null : next;
    }

    /// <summary>
    /// Cleans up orphaned splitters that are no longer needed.
    /// A splitter is orphaned if:
    /// 1. It's at the beginning or end of the dockables list
    /// 2. It's consecutive with another splitter
    /// 3. It's the only dockable in the list
    /// A splitter between two non-splitter dockables is NOT orphaned and should be kept.
    /// </summary>
    protected void CleanupOrphanedSplitters(IDock dock)
    {
        if (dock.VisibleDockables is null || dock.VisibleDockables.Count == 0)
            return;

        bool needsCleanup = true;
        
        // Repeat cleanup until no more orphaned splitters are found
        // This handles cases where removing splitters creates new orphaned splitters
        while (needsCleanup)
        {
            needsCleanup = false;
            var toRemove = new List<IDockable>();
            var dockables = dock.VisibleDockables.ToList();

            // If we only have splitters, remove all of them
            if (dockables.Count > 0 && dockables.All(d => d is ISplitter))
            {
                toRemove.AddRange(dockables);
            }
            else
            {
                // Remove splitters that are at the beginning
                while (dockables.Count > 0 && dockables[0] is ISplitter)
                {
                    toRemove.Add(dockables[0]);
                    dockables.RemoveAt(0);
                }

                // Remove splitters that are at the end
                while (dockables.Count > 0 && dockables[dockables.Count - 1] is ISplitter)
                {
                    toRemove.Add(dockables[dockables.Count - 1]);
                    dockables.RemoveAt(dockables.Count - 1);
                }

                // Remove consecutive splitters - keep only the first one in each sequence
                for (int i = 0; i < dockables.Count - 1; i++)
                {
                    if (dockables[i] is ISplitter)
                    {
                        // Remove all consecutive splitters after this one
                        int j = i + 1;
                        while (j < dockables.Count && dockables[j] is ISplitter)
                        {
                            toRemove.Add(dockables[j]);
                            j++;
                        }
                    }
                }
            }

            // Remove the identified splitters using direct removal to avoid recursion
            foreach (var splitter in toRemove)
            {
                if (dock.VisibleDockables.Contains(splitter))
                {
                    RemoveVisibleDockable(dock, splitter);
                    OnDockableRemoved(splitter);
                    needsCleanup = true; // Check again after removal
                }
            }
        }

        // Update active dockable if it was a splitter that got removed
        if (dock.ActiveDockable is ISplitter || 
            (dock.ActiveDockable is not null && !dock.VisibleDockables.Contains(dock.ActiveDockable)))
        {
            dock.ActiveDockable = dock.VisibleDockables?.FirstOrDefault(d => d is not ISplitter);
        }
    }

    /// <inheritdoc/>
    public virtual void MoveDockable(IDock dock, IDockable sourceDockable, IDockable targetDockable)
    {
        if (dock.VisibleDockables is null)
        {
            return;
        }

        var sourceIndex = dock.VisibleDockables.IndexOf(sourceDockable);
        var targetIndex = dock.VisibleDockables.IndexOf(targetDockable);

        if (sourceIndex >= 0 && targetIndex >= 0 && sourceIndex != targetIndex)
        {
            RemoveVisibleDockableAt(dock, sourceIndex);
            OnDockableRemoved(sourceDockable);
            OnDockableUndocked(sourceDockable, DockOperation.Fill);
            InsertVisibleDockable(dock, targetIndex, sourceDockable);
            OnDockableAdded(sourceDockable);
            OnDockableMoved(sourceDockable);
            OnDockableDocked(sourceDockable, DockOperation.Fill);
            dock.ActiveDockable = sourceDockable;

            // Clean up orphaned splitters that might have been created by the move
            CleanupOrphanedSplitters(dock);
        }
    }

    /// <inheritdoc/>
    public virtual void MovePinnedDockable(IDockable sourceDockable, IDockable targetDockable)
    {
        var rootDock = FindRoot(sourceDockable, _ => true);
        if (rootDock is null)
        {
            return;
        }

        // Find which pinned collection contains both dockables
        var pinnedCollection = GetPinnedCollection(sourceDockable, rootDock);
        if (pinnedCollection is null || !pinnedCollection.Contains(targetDockable))
        {
            return; // Source and target must be in the same pinned collection
        }

        var sourceIndex = pinnedCollection.IndexOf(sourceDockable);
        var targetIndex = pinnedCollection.IndexOf(targetDockable);

        if (sourceIndex >= 0 && targetIndex >= 0 && sourceIndex != targetIndex)
        {
            pinnedCollection.RemoveAt(sourceIndex);
            pinnedCollection.Insert(targetIndex, sourceDockable);
            OnDockableMoved(sourceDockable);
        }
    }

    private IList<IDockable>? GetPinnedCollection(IDockable dockable, IRootDock rootDock)
    {
        if (rootDock.LeftPinnedDockables?.Contains(dockable) == true)
        {
            return rootDock.LeftPinnedDockables;
        }

        if (rootDock.RightPinnedDockables?.Contains(dockable) == true)
        {
            return rootDock.RightPinnedDockables;
        }

        if (rootDock.TopPinnedDockables?.Contains(dockable) == true)
        {
            return rootDock.TopPinnedDockables;
        }

        if (rootDock.BottomPinnedDockables?.Contains(dockable) == true)
        {
            return rootDock.BottomPinnedDockables;
        }

        return null;
    }

    /// <inheritdoc/>
    public virtual void MoveDockable(IDock sourceDock, IDock targetDock, IDockable sourceDockable, IDockable? targetDockable)
    {
        UnpinDockable(sourceDockable);

        if (targetDock.VisibleDockables is null)
        {
            targetDock.VisibleDockables = CreateList<IDockable>();
            if (targetDock.VisibleDockables is null)
            {
                return;
            }
        }

        var isSameOwner = sourceDock == targetDock;

        var targetIndex = 0;

        if (sourceDock.VisibleDockables is not null && targetDock.VisibleDockables is not null && targetDock.VisibleDockables.Count > 0)
        {
            if (isSameOwner)
            {
                var sourceIndex = sourceDock.VisibleDockables.IndexOf(sourceDockable);

                if (targetDockable is not null)
                {
                    targetIndex = targetDock.VisibleDockables.IndexOf(targetDockable);
                }
                else
                {
                    targetIndex = targetDock.VisibleDockables.Count - 1;
                }

                if (sourceIndex == targetIndex)
                {
                    return;
                }
            }
            else
            {
                if (targetDockable is not null)
                {
                    targetIndex = targetDock.VisibleDockables.IndexOf(targetDockable);
                    if (targetIndex >= 0)
                    {
                        targetIndex += 1;
                    }
                    else
                    {
                        targetIndex = targetDock.VisibleDockables.Count - 1;
                    }
                }
                else
                {
                    targetIndex = targetDock.VisibleDockables.Count - 1;
                }
            }
        }

        if (sourceDock.VisibleDockables is not null && targetDock.VisibleDockables is not null)
        {
            if (isSameOwner)
            {
                var sourceIndex = sourceDock.VisibleDockables.IndexOf(sourceDockable);
                if (sourceIndex < targetIndex)
                {
                    InsertVisibleDockable(targetDock, targetIndex + 1, sourceDockable);
                    OnDockableAdded(sourceDockable);
                    RemoveVisibleDockableAt(targetDock, sourceIndex);
                    OnDockableRemoved(sourceDockable);
                    OnDockableUndocked(sourceDockable, DockOperation.Fill);
                    OnDockableMoved(sourceDockable);
                    OnDockableDocked(sourceDockable, DockOperation.Fill);
                }
                else
                {
                    var removeIndex = sourceIndex + 1;
                    if (targetDock.VisibleDockables.Count + 1 > removeIndex)
                    {
                        InsertVisibleDockable(targetDock, targetIndex, sourceDockable);
                        OnDockableAdded(sourceDockable);
                        RemoveVisibleDockableAt(targetDock, removeIndex);
                        OnDockableRemoved(sourceDockable);
                        OnDockableUndocked(sourceDockable, DockOperation.Fill);
                        OnDockableMoved(sourceDockable);
                        OnDockableDocked(sourceDockable, DockOperation.Fill);
                    }
                }

                // Clean up orphaned splitters in the dock where the move occurred
                CleanupOrphanedSplitters(targetDock);
            }
            else
            {
                var deferCollapse = sourceDock is IRootDock { Window: { } };

                RemoveDockable(sourceDockable, !deferCollapse);
                OnDockableUndocked(sourceDockable, DockOperation.Fill);
                InsertVisibleDockable(targetDock, targetIndex, sourceDockable);
                
                InitDockable(sourceDockable, targetDock);
                targetDock.ActiveDockable = sourceDockable;
                
                OnDockableAdded(sourceDockable);
                OnDockableMoved(sourceDockable);
                OnDockableDocked(sourceDockable, DockOperation.Fill);

                // Clean up orphaned splitters in both source and target docks
                // Note: sourceDock splitter cleanup already happened inside RemoveDockable above
                CleanupOrphanedSplitters(targetDock);

                if (deferCollapse)
                {
                    // Now that the target commit has succeeded, collapse the (now empty)
                    // floating source root. This is what removes its HostWindow, so it
                    // must come last.
                    CollapseDock(sourceDock);
                }
            }
        }
    }

    /// <inheritdoc/>
    public virtual void SwapDockable(IDock dock, IDockable sourceDockable, IDockable targetDockable)
    {
        if (dock.VisibleDockables is null)
        {
            return;
        }

        var sourceIndex = dock.VisibleDockables.IndexOf(sourceDockable);
        var targetIndex = dock.VisibleDockables.IndexOf(targetDockable);

        if (sourceIndex >= 0 && targetIndex >= 0 && sourceIndex != targetIndex)
        {
            var originalSourceDockable = dock.VisibleDockables[sourceIndex];
            var originalTargetDockable = dock.VisibleDockables[targetIndex];

            dock.VisibleDockables[targetIndex] = originalSourceDockable;
            OnDockableRemoved(originalTargetDockable);
            OnDockableAdded(originalSourceDockable);
            dock.VisibleDockables[sourceIndex] = originalTargetDockable;
            OnDockableAdded(originalTargetDockable);
            OnDockableSwapped(originalSourceDockable);
            OnDockableSwapped(originalTargetDockable);
            dock.ActiveDockable = originalTargetDockable;

            // Clean up orphaned splitters that might have been created by the swap
            CleanupOrphanedSplitters(dock);
        }
    }

    /// <inheritdoc/>
    public virtual void SwapDockable(IDock sourceDock, IDock targetDock, IDockable sourceDockable, IDockable targetDockable)
    {
        if (sourceDock.VisibleDockables is null || targetDock.VisibleDockables is null)
        {
            return;
        }

        var sourceIndex = sourceDock.VisibleDockables.IndexOf(sourceDockable);
        var targetIndex = targetDock.VisibleDockables.IndexOf(targetDockable);

        if (sourceIndex >= 0 && targetIndex >= 0)
        {
            var originalSourceDockable = sourceDock.VisibleDockables[sourceIndex];
            var originalTargetDockable = targetDock.VisibleDockables[targetIndex];
            sourceDock.VisibleDockables[sourceIndex] = originalTargetDockable;
            targetDock.VisibleDockables[targetIndex] = originalSourceDockable;

            InitDockable(originalSourceDockable, targetDock);
            InitDockable(originalTargetDockable, sourceDock);

            OnDockableSwapped(originalTargetDockable);
            OnDockableSwapped(originalSourceDockable);

            sourceDock.ActiveDockable = originalTargetDockable;
            targetDock.ActiveDockable = originalSourceDockable;

            // Clean up orphaned splitters in both docks
            CleanupOrphanedSplitters(sourceDock);
            CleanupOrphanedSplitters(targetDock);
        }
    }

    /// <inheritdoc/>
    public bool IsDockablePinned(IDockable dockable, IRootDock? rootDock = null)
    {
        if (rootDock == null)
        {
            rootDock = FindRoot(dockable);

            if (rootDock == null)
            {
                return false;
            }
        }

        if (rootDock.LeftPinnedDockables is not null)
        {
            if (rootDock.LeftPinnedDockables.Contains(dockable))
            {
                return true;
            }
        }

        if (rootDock.RightPinnedDockables is not null)
        {
            if (rootDock.RightPinnedDockables.Contains(dockable))
            {
                return true;
            }
        }

        if (rootDock.TopPinnedDockables is not null)
        {
            if (rootDock.TopPinnedDockables.Contains(dockable))
            {
                return true;
            }
        }

        if (rootDock.BottomPinnedDockables is not null)
        {
            if (rootDock.BottomPinnedDockables.Contains(dockable))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc/>
    public void HidePreviewingDockables(IRootDock rootDock)
    {
        HidePreviewingDockablesInternal(rootDock, respectKeepVisible: true);
    }

    private void HidePreviewingDockablesInternal(IRootDock rootDock, bool respectKeepVisible)
    {
        if (rootDock.PinnedDock is not { VisibleDockables: { } visibleDockables } pinnedDock)
        {
            return;
        }

        var dockables = visibleDockables.ToList();
        foreach (var dockable in dockables)
        {
            if (respectKeepVisible && dockable.KeepPinnedDockableVisible)
            {
                continue;
            }

            var restoreOwner = dockable.OriginalOwner as IDock;
            if (restoreOwner is null || !IsOwnerAttached(rootDock, restoreOwner))
            {
                restoreOwner = rootDock;
            }
            // A root may pin content from one of its floating layouts. Keep
            // ownership in the root that contains the pin while remembering the
            // other layout for a later unpin, including repeated previews.
            if (IsDockablePinned(dockable, rootDock) && !ReferenceEquals(FindRoot(restoreOwner), rootDock))
            {
                dockable.Owner = rootDock;
            }
            else
            {
                dockable.Owner = restoreOwner;
                dockable.OriginalOwner = null;
            }
            RemoveVisibleDockable(rootDock.PinnedDock, dockable);
        }

        if (visibleDockables.Count == 0)
        {
            pinnedDock.ActiveDockable = null;
            rootDock.PinnedDock = null;
        }
        else if (pinnedDock.ActiveDockable is null
                 || pinnedDock.ActiveDockable is ISplitter
                 || !visibleDockables.Contains(pinnedDock.ActiveDockable))
        {
            pinnedDock.ActiveDockable = visibleDockables.FirstOrDefault(d => d is not ISplitter);
        }
    }

    /// <inheritdoc/>
    public void PreviewPinnedDockable(IDockable dockable)
    {
        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock is null)
        {
            return;
        }

        HidePreviewingDockablesInternal(rootDock, respectKeepVisible: false);

        var owner = dockable.Owner;
        
        // For pinned dockables, determine alignment based on which pinned collection they belong to
        var alignment = GetPinnedDockableAlignment(dockable, rootDock);
        
        // If not found in pinned collections, fall back to owner alignment
        if (alignment == Alignment.Unset)
        {
            alignment = (owner as IToolDock)?.Alignment ?? Alignment.Unset;
        }

        rootDock.PinnedDock ??= CreateToolDock();
        rootDock.PinnedDock.Alignment = alignment;
        
        // Disable dropping into the preview dock since it's only for preview purposes
        rootDock.PinnedDock.CanDrop = false;

        RemoveAllVisibleDockables(rootDock.PinnedDock);

        if (rootDock.PinnedDock.VisibleDockables?.Contains(dockable) != true)
        {
            if (dockable.OriginalOwner is null && owner is IDock ownerDock)
            {
                // Track the previous dock owner to restore previewed dockables safely.
                dockable.OriginalOwner = ownerDock;
            }
            AddVisibleDockable(rootDock.PinnedDock!, dockable);
        }

        InitDockable(rootDock.PinnedDock, rootDock);
        rootDock.PinnedDock.ActiveDockable = dockable;
    }

    /// <inheritdoc/>
    public void TogglePreviewPinnedDockable(IDockable dockable)
    {
        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock is null)
        {
            return;
        }

        if (rootDock.PinnedDock?.VisibleDockables?.Contains(dockable) == true)
        {
            HidePreviewingDockablesInternal(rootDock, respectKeepVisible: false);
            return;
        }

        PreviewPinnedDockable(dockable);
    }

    private Alignment GetPinnedDockableAlignment(IDockable dockable, IRootDock rootDock)
    {
        if (rootDock.LeftPinnedDockables?.Contains(dockable) == true)
        {
            return Alignment.Left;
        }

        if (rootDock.RightPinnedDockables?.Contains(dockable) == true)
        {
            return Alignment.Right;
        }

        if (rootDock.TopPinnedDockables?.Contains(dockable) == true)
        {
            return Alignment.Top;
        }

        if (rootDock.BottomPinnedDockables?.Contains(dockable) == true)
        {
            return Alignment.Bottom;
        }

        return Alignment.Unset;
    }

    private void UpdatePinnedBoundsFromVisible(IDockable dockable, IDock owner)
    {
        dockable.GetVisibleBounds(out _, out _, out var width, out var height);

        if (!IsValidSize(width) || !IsValidSize(height))
        {
            owner.GetVisibleBounds(out _, out _, out width, out height);
        }

        if (!IsValidSize(width) || !IsValidSize(height))
        {
            return;
        }

        dockable.SetPinnedBounds(0, 0, width, height);
    }

    private static bool IsValidSize(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
    }

    private static double ResolveFloatingSize(double dockableSize, double ownerSize, double fallbackSize)
    {
        if (IsValidSize(dockableSize) && dockableSize > MinimumTrackedFloatingSize)
        {
            return dockableSize;
        }

        if (IsValidSize(ownerSize) && ownerSize > MinimumTrackedFloatingSize)
        {
            return ownerSize;
        }

        return fallbackSize;
    }

    /// <inheritdoc/>
    public virtual void PinDockable(IDockable dockable)
    {
        if (!DockCapabilityResolver.IsEnabled(dockable, DockCapability.Pin, DockCapabilityResolver.ResolveOperationDock(dockable)))
        {
            return;
        }

        PinDockableCore(dockable);
    }

    /// <summary>
    /// Toggles a dockable's pinned state without evaluating capability policy.
    /// </summary>
    /// <param name="dockable">The dockable to pin or unpin.</param>
    /// <remarks>
    /// Derived factories can use this operation when their programmatic API has
    /// different eligibility rules from <see cref="PinDockable"/>. Native ownership,
    /// preview cleanup, selection, and pin notifications are preserved.
    /// </remarks>
    protected virtual void PinDockableCore(IDockable dockable)
    {
        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock is null)
        {
            return;
        }

        PinDockableCore(dockable, rootDock, null);
    }

    /// <summary>
    /// Toggles pinning in a specified root, optionally restoring to a caller-selected tool dock.
    /// </summary>
    /// <param name="dockable">The dockable to pin or unpin.</param>
    /// <param name="rootDock">The root that owns the pinned collection.</param>
    /// <param name="unpinDock">The destination when unpinning, or null to use native destination resolution.</param>
    /// <remarks>
    /// Capability policy is not evaluated. Pinning content from another root
    /// transfers native ownership while retaining its original tool dock.
    /// The caller is responsible for selecting an attached root and destination.
    /// </remarks>
    protected virtual void PinDockableCore(IDockable dockable, IRootDock rootDock, IToolDock? unpinDock)
    {
        if (dockable.Owner is not IToolDock toolDock)
        {
            if (IsDockablePinned(dockable, rootDock))
            {
                UnpinDockableInternal(dockable, rootDock, null, isVisible: false, unpinDock);
            }
            return;
        }

        var isVisible = toolDock.VisibleDockables?.Contains(dockable) == true;
        var isPinned = IsDockablePinned(dockable, rootDock);

        var originalToolDock = dockable.OriginalOwner as IToolDock;
        var alignment = originalToolDock?.Alignment ?? toolDock.Alignment;

        if (isVisible && !isPinned)
        {
            // Pin dockable.
            UpdatePinnedBoundsFromVisible(dockable, toolDock);

            switch (alignment)
            {
                case Alignment.Unset:
                case Alignment.Left:
                {
                    rootDock.LeftPinnedDockables ??= CreateList<IDockable>();
                    break;
                }
                case Alignment.Right:
                {
                    rootDock.RightPinnedDockables ??= CreateList<IDockable>();
                    break;
                }
                case Alignment.Top:
                {
                    rootDock.TopPinnedDockables ??= CreateList<IDockable>();
                    break;
                }
                case Alignment.Bottom:
                {
                    rootDock.BottomPinnedDockables ??= CreateList<IDockable>();
                    break;
                }
            }

            if (toolDock.VisibleDockables is not null)
            {
                RemoveVisibleDockable(toolDock, dockable);
                OnDockableRemoved(dockable);
            }

            if (!ReferenceEquals(FindRoot(toolDock), rootDock))
            {
                dockable.OriginalOwner = toolDock;
                InitDockable(dockable, rootDock);
            }

            switch (alignment)
            {
                case Alignment.Unset:
                case Alignment.Left:
                {
                    if (rootDock.LeftPinnedDockables is not null)
                    {
                        rootDock.LeftPinnedDockables.Add(dockable);
                        OnDockablePinned(dockable);
                    }

                    break;
                }
                case Alignment.Right:
                {
                    if (rootDock.RightPinnedDockables is not null)
                    {
                        rootDock.RightPinnedDockables.Add(dockable);
                        OnDockablePinned(dockable);
                    }

                    break;
                }
                case Alignment.Top:
                {
                    if (rootDock.TopPinnedDockables is not null)
                    {
                        rootDock.TopPinnedDockables.Add(dockable);
                        OnDockablePinned(dockable);
                    }

                    break;
                }
                case Alignment.Bottom:
                {
                    if (rootDock.BottomPinnedDockables is not null)
                    {
                        rootDock.BottomPinnedDockables.Add(dockable);
                        OnDockablePinned(dockable);
                    }

                    break;
                }
            }

            UpdateDockingWindowState(dockable);

            // TODO: Handle ActiveDockable state.
            // TODO: Handle IsExpanded property of IToolDock.
            // TODO: Handle AutoHide property of IToolDock.
        }
        else if (isPinned)
        {
            // Unpin dockable.
            UnpinDockableInternal(dockable, rootDock, toolDock, isVisible, unpinDock);

            UpdateDockingWindowState(dockable);

            // TODO: Handle ActiveDockable state.
            // TODO: Handle IsExpanded property of IToolDock.
            // TODO: Handle AutoHide property of IToolDock.
        }
        else
        {
            // TODO: Handle invalid state.
        }
    }

    private void UnpinDockableInternal(IDockable dockable, IRootDock rootDock, IToolDock? currentOwner, bool isVisible, IToolDock? unpinDock)
    {
        var previewDock = rootDock.PinnedDock;
        var originalOwner = dockable.OriginalOwner as IToolDock;
        var alignment = GetPinnedDockableAlignment(dockable, rootDock);
        if (alignment == Alignment.Unset)
        {
            alignment = originalOwner?.Alignment ?? currentOwner?.Alignment ?? Alignment.Left;
        }

        RemovePinnedDockable(rootDock, dockable, alignment);

        if (isVisible)
        {
            // Close preview and reset Owner/OriginalOwner for all previewed items.
            HidePreviewingDockablesInternal(rootDock, respectKeepVisible: false);
        }

        var targetOwner = unpinDock ?? originalOwner;
        if (unpinDock is null && targetOwner is not null && (!IsOwnerAttached(rootDock, targetOwner) || !IsOwnerAligned(targetOwner, alignment)))
        {
            targetOwner = null;
        }

        if (targetOwner is null && currentOwner is not null && currentOwner != previewDock)
        {
            if (IsOwnerAttached(rootDock, currentOwner) && IsOwnerAligned(currentOwner, alignment))
            {
                targetOwner = currentOwner;
            }
        }

        if (targetOwner is null)
        {
            targetOwner = FindToolDockByAlignment(rootDock, alignment) ?? CreateToolDockForUnpin(rootDock, alignment);
        }

        AddVisibleDockable(targetOwner, dockable);
        OnDockableAdded(dockable);
        InitDockable(dockable, targetOwner);
        targetOwner.ActiveDockable = dockable;
        dockable.OriginalOwner = null;
        UpdateDockingWindowState(dockable);
    }

    private bool IsOwnerAttached(IRootDock rootDock, IDock owner)
    {
        if (ReferenceEquals(rootDock, owner))
        {
            return true;
        }

        if (Find(rootDock, dockable => ReferenceEquals(dockable, owner)).Any())
        {
            return true;
        }

        if (rootDock.HiddenDockables is not null)
        {
            if (rootDock.HiddenDockables.Contains(owner))
            {
                return true;
            }

            foreach (var hiddenDock in rootDock.HiddenDockables.OfType<IDock>())
            {
                if (Find(hiddenDock, dockable => ReferenceEquals(dockable, owner)).Any())
                {
                    return true;
                }
            }
        }

        if (rootDock.Windows is null)
        {
            return false;
        }

        foreach (var window in rootDock.Windows)
        {
            var layout = window.Layout;
            if (layout is null)
            {
                continue;
            }

            if (ReferenceEquals(layout, owner))
            {
                return true;
            }

            if (layout is IDock dock && Find(dock, dockable => ReferenceEquals(dockable, owner)).Any())
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOwnerAligned(IDock owner, Alignment alignment)
    {
        if (alignment == Alignment.Unset)
        {
            return true;
        }

        return owner is IToolDock toolDock && toolDock.Alignment == alignment;
    }

    private void RemovePinnedDockable(IRootDock rootDock, IDockable dockable, Alignment alignment)
    {
        var removed = false;

        void TryRemove(IList<IDockable>? list)
        {
            if (list?.Remove(dockable) == true)
            {
                removed = true;
            }
        }

        switch (alignment)
        {
            case Alignment.Left:
                TryRemove(rootDock.LeftPinnedDockables);
                break;
            case Alignment.Right:
                TryRemove(rootDock.RightPinnedDockables);
                break;
            case Alignment.Top:
                TryRemove(rootDock.TopPinnedDockables);
                break;
            case Alignment.Bottom:
                TryRemove(rootDock.BottomPinnedDockables);
                break;
            case Alignment.Unset:
                break;
        }

        // Defensive cleanup if duplicates slipped in.
        TryRemove(rootDock.LeftPinnedDockables);
        TryRemove(rootDock.RightPinnedDockables);
        TryRemove(rootDock.TopPinnedDockables);
        TryRemove(rootDock.BottomPinnedDockables);

        if (removed)
        {
            OnDockableUnpinned(dockable);
        }
    }

    private IToolDock CreateToolDockForUnpin(IRootDock rootDock, Alignment alignment)
    {
        var targetToolDock = CreateToolDock();
        targetToolDock.Title = nameof(IToolDock);
        targetToolDock.Alignment = alignment;
        targetToolDock.VisibleDockables = CreateList<IDockable>();

        // Choose an anchor dock to split next to.
        var anchorDock = GetPreferredAnchorDock(rootDock) ?? rootDock.ActiveDockable as IDock;
        if (anchorDock is not null)
        {
            var op = alignment switch
            {
                Alignment.Left => DockOperation.Left,
                Alignment.Right => DockOperation.Right,
                Alignment.Top => DockOperation.Top,
                Alignment.Bottom => DockOperation.Bottom,
                _ => DockOperation.Left
            };
            SplitToDock(anchorDock, targetToolDock, op);
        }
        else
        {
            // As a last resort, attach directly to root if empty structure.
            rootDock.VisibleDockables ??= CreateList<IDockable>();
            AddVisibleDockable(rootDock, targetToolDock);
            OnDockableAdded(targetToolDock);
            InitDockable(targetToolDock, rootDock);
        }

        return targetToolDock;
    }

    private IToolDock? FindToolDockByAlignment(IRootDock root, Alignment alignment)
    {
        foreach (var d in Find(root, x => x is IToolDock td && td.Alignment == alignment))
        {
            if (d is IToolDock td)
                return td;
        }
        return null;
    }

    private IDock? GetPreferredAnchorDock(IRootDock root)
    {
        // Prefer the first visible dockable that is a dock and not the PinnedDock
        var result = Find(root, x => x is IDock && x != root && x != root.PinnedDock);
        foreach (var item in result)
        {
            return (IDock)item;
        }
        return null;
    }

    /// <inheritdoc/>
    public void UnpinDockable(IDockable dockable)
    {
        if (IsDockablePinned(dockable))
        {
            PinDockable(dockable);
        }
    }

    /// <inheritdoc/>
    public virtual void FloatDockable(IDockable dockable)
    {
        FloatDockable(dockable, null);
    }

    /// <inheritdoc/>
    public virtual void FloatDockable(IDockable dockable, DockWindowOptions? options)
    {
        if (!DockCapabilityResolver.IsEnabled(dockable, DockCapability.Float, DockCapabilityResolver.ResolveOperationDock(dockable)))
        {
            return;
        }

        if (dockable.Owner is not IDock dock)
        {
            return;
        }

        UnpinDockable(dockable);

        dock.GetPointerScreenPosition(out var dockPointerScreenX, out var dockPointerScreenY);
        dockable.GetPointerScreenPosition(out var dockablePointerScreenX, out var dockablePointerScreenY);

        if (double.IsNaN(dockablePointerScreenX))
        {
            dockablePointerScreenX = dockPointerScreenX;
        }
        if (double.IsNaN(dockablePointerScreenY))
        {
            dockablePointerScreenY = dockPointerScreenY;
        }

        dock.GetVisibleBounds(out var ownerX, out var ownerY, out var ownerWidth, out var ownerHeight);
        dockable.GetVisibleBounds(out var dockableX, out var dockableY, out var dockableWidth, out var dockableHeight);

        if (double.IsNaN(dockablePointerScreenX))
        {
            dockablePointerScreenX = !double.IsNaN(dockableX) ? dockableX : !double.IsNaN(ownerX) ? ownerX : 0;
        }
        if (double.IsNaN(dockablePointerScreenY))
        {
            dockablePointerScreenY = !double.IsNaN(dockableY) ? dockableY : !double.IsNaN(ownerY) ? ownerY : 0;
        }
        dockableWidth = ResolveFloatingSize(dockableWidth, ownerWidth, DefaultFloatingWidth);
        dockableHeight = ResolveFloatingSize(dockableHeight, ownerHeight, DefaultFloatingHeight);

        PrepareWindowOptionsForDockable(dockable, options);
        SplitToWindow(dock, dockable, dockablePointerScreenX, dockablePointerScreenY, dockableWidth, dockableHeight, options);
    }

    /// <inheritdoc/>
    public virtual void FloatAllDockables(IDockable dockable)
    {
        FloatAllDockables(dockable, null);
    }

    /// <inheritdoc/>
    public virtual void FloatAllDockables(IDockable dockable, DockWindowOptions? options)
    {
        if (!DockCapabilityResolver.IsEnabled(dockable, DockCapability.Float, DockCapabilityResolver.ResolveOperationDock(dockable)))
        {
            return;
        }

        if (dockable.Owner is not IDock dock || dock.VisibleDockables is null)
        {
            return;
        }

        var sourceRootDock = FindRoot(dock, _ => true);
        if (sourceRootDock is null)
        {
            return;
        }

        var rootDock = ResolveWindowCollectionRoot(sourceRootDock);

        PrepareWindowOptionsForDockable(dockable, options);

        dock.GetPointerScreenPosition(out var pointerX, out var pointerY);
        dock.GetVisibleBounds(out var ownerX, out var ownerY, out var ownerWidth, out var ownerHeight);

        if (double.IsNaN(pointerX))
        {
            pointerX = !double.IsNaN(ownerX) ? ownerX : 0;
        }
        if (double.IsNaN(pointerY))
        {
            pointerY = !double.IsNaN(ownerY) ? ownerY : 0;
        }

        var width = ResolveFloatingSize(double.NaN, ownerWidth, DefaultFloatingWidth);
        var height = ResolveFloatingSize(double.NaN, ownerHeight, DefaultFloatingHeight);

        IDock targetDock = dock switch
        {
            IDocumentDock => CreateDocumentDock(),
            IToolDock => CreateToolDock(),
            _ => CreateDockDock()
        };

        targetDock.Title = dock.Title;
        targetDock.Id = dock.Id;
        targetDock.VisibleDockables = CreateList<IDockable>();

        if (dock is IDocumentDock sourceDoc && targetDock is IDocumentDock targetDoc)
        {
            targetDoc.CanCreateDocument = sourceDoc.CanCreateDocument;
            targetDoc.EnableWindowDrag = sourceDoc.EnableWindowDrag;

            if (sourceDoc is IDocumentDockContent sourceContent && targetDoc is IDocumentDockContent targetContent)
            {
                targetContent.DocumentTemplate = sourceContent.DocumentTemplate;
            }

            if (sourceDoc is IItemsSourceDock sourceDocumentItemsDock
                && targetDoc is IItemsSourceDock targetDocumentItemsDock)
            {
                targetDocumentItemsDock.DocumentItemContainerTheme = sourceDocumentItemsDock.DocumentItemContainerTheme;
                targetDocumentItemsDock.DocumentItemTemplateSelector = sourceDocumentItemsDock.DocumentItemTemplateSelector;
                targetDocumentItemsDock.CanUpdateItemsSourceOnUnregister = sourceDocumentItemsDock.CanUpdateItemsSourceOnUnregister;
            }

            if (sourceDoc is IDocumentDockFactory sourceDocFactory && targetDoc is IDocumentDockFactory targetDocFactory)
            {
                targetDocFactory.DocumentFactory = sourceDocFactory.DocumentFactory;
            }
        }

        if (dock is IToolDock sourceTool && targetDock is IToolDock targetTool)
        {
            targetTool.Alignment = sourceTool.Alignment;
            targetTool.IsExpanded = sourceTool.IsExpanded;
            targetTool.AutoHide = sourceTool.AutoHide;
            targetTool.GripMode = sourceTool.GripMode;

            if (sourceTool is IToolDockContent sourceToolContent && targetTool is IToolDockContent targetToolContent)
            {
                targetToolContent.ToolTemplate = sourceToolContent.ToolTemplate;
            }

            if (sourceTool is IToolItemsSourceDock sourceToolItemsDock
                && targetTool is IToolItemsSourceDock targetToolItemsDock)
            {
                targetToolItemsDock.ToolItemContainerTheme = sourceToolItemsDock.ToolItemContainerTheme;
                targetToolItemsDock.ToolItemTemplateSelector = sourceToolItemsDock.ToolItemTemplateSelector;
                targetToolItemsDock.CanUpdateItemsSourceOnUnregister = sourceToolItemsDock.CanUpdateItemsSourceOnUnregister;
            }
        }

        var dockables = dock.VisibleDockables.ToList();
        foreach (var d in dockables)
        {
            // move dockables one by one but do not force collapse when the
            // owner dock declares it should stay visible
            RemoveDockable(d, dock.IsCollapsable);
            AddDockable(targetDock, d);
            OnDockableMoved(d);
            targetDock.ActiveDockable = d;
        }

        var window = CreateWindowFrom(targetDock, options);
        if (window is not null)
        {
            AddWindow(rootDock, window);
            window.X = pointerX;
            window.Y = pointerY;
            window.Width = width;
            window.Height = height;
            window.Present(window.IsModal);

            if (window.Layout is { })
            {
                SetFocusedDockable(window.Layout, targetDock.ActiveDockable);
            }
        }
    }

    /// <inheritdoc/>
    public virtual void DockAsDocument(IDockable dockable)
    {
        if (!DockCapabilityResolver.IsEnabled(dockable, DockCapability.DockAsDocument, DockCapabilityResolver.ResolveOperationDock(dockable)))
        {
            return;
        }

        if (dockable.Owner is not IDock sourceDock)
        {
            return;
        }

        var rootDock = FindRoot(sourceDock, _ => true);
        if (rootDock is null)
        {
            return;
        }

        var target = FindDockable(rootDock, d => d is IDocumentDock) as IDock;
        if (target is null)
        {
            return;
        }

        var targetDockable = target.VisibleDockables?.LastOrDefault();

        MoveDockable(sourceDock, target, dockable, targetDockable);
    }

    /// <inheritdoc/>
    public virtual void CloseDockable(IDockable? dockable)
    {
        if (dockable is null)
        {
            return;
        }

        if (dockable.Owner is IDock dock &&
            !dock.CanCloseLastDockable &&
            dock.VisibleDockables?.Count <= 1)
        {
            return;
        }

        if (!DockCapabilityResolver.IsEnabled(dockable, DockCapability.Close, DockCapabilityResolver.ResolveOperationDock(dockable)))
        {
            return;
        }

        CloseDockableCore(dockable);
    }

    /// <summary>
    /// Closes a dockable without evaluating capability or last-child policy.
    /// </summary>
    /// <param name="dockable">The dockable to close.</param>
    /// <remarks>
    /// Derived factories can use this operation when their programmatic API has
    /// different eligibility rules from <see cref="CloseDockable"/>. Closing can
    /// still be canceled, and ItemsSource removal, hide-on-close behavior, and
    /// native lifecycle notifications are preserved.
    /// </remarks>
    protected virtual void CloseDockableCore(IDockable dockable)
    {
        if (OnDockableClosing(dockable))
        {
            // Source-generated dockables should be removed (not hidden) so UI state
            // stays in sync with ItemsSource collections.
            var isItemsSourceDockable = HandleItemsSourceDockableClosing(dockable);

            var hide = !isItemsSourceDockable
                       && ((dockable is ITool && HideToolsOnClose)
                           || (dockable is IDocument && HideDocumentsOnClose));

            if (hide)
            {
                HideDockable(dockable);
            }
            else
            {
                RemoveDockable(dockable, true);
            }

            OnDockableClosed(dockable);
        }
    }

    /// <summary>
    /// Handles closing of dockables that were generated from ItemsSource by removing the source item from the collection.
    /// </summary>
    /// <param name="dockable">The dockable being closed.</param>
    /// <returns>True if the dockable originated from an ItemsSource collection.</returns>
    protected virtual bool HandleItemsSourceDockableClosing(IDockable dockable)
    {
        if (dockable is IDocument document
            && ResolveDocumentItemsSourceDock(dockable) is { } itemsSourceDock)
        {
            var sourceItem = document.Context;
            if (sourceItem != null)
            {
                itemsSourceDock.RemoveItemFromSource(sourceItem);
            }

            return true;
        }

        if (dockable is ITool tool
            && ResolveToolItemsSourceDock(dockable) is { } toolItemsSourceDock)
        {
            var sourceItem = tool.Context;
            if (sourceItem != null)
            {
                toolItemsSourceDock.RemoveItemFromSource(sourceItem);
            }

            return true;
        }

        return false;
    }

    private IItemsSourceDock? ResolveDocumentItemsSourceDock(IDockable dockable)
    {
        if (dockable.Owner is IItemsSourceDock ownerItemsSourceDock
            && ownerItemsSourceDock.IsDocumentFromItemsSource(dockable))
        {
            return ownerItemsSourceDock;
        }

        if (GetTrackedItemsSourceOwner(dockable) is IItemsSourceDock trackedItemsSourceDock
            && trackedItemsSourceDock.IsDocumentFromItemsSource(dockable))
        {
            return trackedItemsSourceDock;
        }

        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock is null)
        {
            return null;
        }

        foreach (var item in Find(rootDock, _ => true))
        {
            if (item is IItemsSourceDock itemsSourceDock
                && itemsSourceDock.IsDocumentFromItemsSource(dockable))
            {
                return itemsSourceDock;
            }
        }

        return null;
    }

    private IToolItemsSourceDock? ResolveToolItemsSourceDock(IDockable dockable)
    {
        if (dockable.Owner is IToolItemsSourceDock ownerItemsSourceDock
            && ownerItemsSourceDock.IsToolFromItemsSource(dockable))
        {
            return ownerItemsSourceDock;
        }

        if (GetTrackedItemsSourceOwner(dockable) is IToolItemsSourceDock trackedItemsSourceDock
            && trackedItemsSourceDock.IsToolFromItemsSource(dockable))
        {
            return trackedItemsSourceDock;
        }

        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock is null)
        {
            return null;
        }

        foreach (var item in Find(rootDock, _ => true))
        {
            if (item is IToolItemsSourceDock itemsSourceDock
                && itemsSourceDock.IsToolFromItemsSource(dockable))
            {
                return itemsSourceDock;
            }
        }

        return null;
    }

    private void CloseDockablesRange(IDock dock, int start, int end, IDockable? excluding = null)
    {
        if (dock.VisibleDockables is null)
        {
            return;
        }

        for (var i = end; i >= start; --i)
        {
            if (excluding == null || dock.VisibleDockables[i] != excluding)
            {
                CloseDockable(dock.VisibleDockables[i]);
            }
        }
    }

    /// <inheritdoc/>
    public virtual void CloseOtherDockables(IDockable dockable)
    {
        if (dockable.Owner is not IDock dock || dock.VisibleDockables is null)
        {
            return;
        }

        CloseDockablesRange(dock, 0, dock.VisibleDockables.Count - 1, dockable);
    }

    /// <inheritdoc/>
    public virtual void CloseAllDockables(IDockable dockable)
    {
        if (dockable.Owner is not IDock dock || dock.VisibleDockables is null)
        {
            return;
        }

        CloseDockablesRange(dock, 0, dock.VisibleDockables.Count - 1);
    }

    /// <inheritdoc/>
    public virtual void CloseLeftDockables(IDockable dockable)
    {
        if (dockable.Owner is not IDock dock || dock.VisibleDockables is null)
        {
            return;
        }

        int indexOf = dock.VisibleDockables.IndexOf(dockable);
        if (indexOf == -1)
        {
            return;
        }

        CloseDockablesRange(dock, 0, indexOf - 1);
    }

    /// <inheritdoc/>
    public virtual void CloseRightDockables(IDockable dockable)
    {
        if (dockable.Owner is not IDock dock || dock.VisibleDockables is null)
        {
            return;
        }

        int indexOf = dock.VisibleDockables.IndexOf(dockable);
        if (indexOf == -1)
        {
            return;
        }

        CloseDockablesRange(dock, indexOf + 1, dock.VisibleDockables.Count - 1);
    }

    /// <inheritdoc/>
    public virtual void NewHorizontalDocumentDock(IDockable dockable)
    {
        if (dockable.Owner is not IDock dock)
        {
            return;
        }

        var newDock = CreateDocumentDock();
        newDock.Title = nameof(IDocumentDock);
        newDock.VisibleDockables = CreateList<IDockable>();

        if (dock is IDocumentDock sourceDock && newDock is IDocumentDock targetDock)
        {
            targetDock.Id = sourceDock.Id;
            targetDock.CanCreateDocument = sourceDock.CanCreateDocument;
            targetDock.EnableWindowDrag = sourceDock.EnableWindowDrag;
            targetDock.LayoutMode = sourceDock.LayoutMode;

            if (sourceDock is IDocumentDockContent sdc && targetDock is IDocumentDockContent tdc)
            {
                tdc.DocumentTemplate = sdc.DocumentTemplate;
            }

            if (sourceDock is IItemsSourceDock sourceDocumentItemsDock
                && targetDock is IItemsSourceDock targetDocumentItemsDock)
            {
                targetDocumentItemsDock.DocumentItemContainerTheme = sourceDocumentItemsDock.DocumentItemContainerTheme;
                targetDocumentItemsDock.DocumentItemTemplateSelector = sourceDocumentItemsDock.DocumentItemTemplateSelector;
                targetDocumentItemsDock.CanUpdateItemsSourceOnUnregister = sourceDocumentItemsDock.CanUpdateItemsSourceOnUnregister;
            }

            if (sourceDock is IDocumentDockFactory sfd && targetDock is IDocumentDockFactory tfd)
            {
                tfd.DocumentFactory = sfd.DocumentFactory;
            }
        }

        SplitToDock(dock, newDock, DockOperation.Right);
        MoveDockable(dock, newDock, dockable, null);
    }

    /// <inheritdoc/>
    public virtual void SetDocumentDockTabsLayout(IDockable dockable, DocumentTabLayout layout)
    {
        if (dockable is IDocumentDock documentDock)
        {
            documentDock.TabsLayout = layout;
        }
    }

    /// <inheritdoc/>
    public void SetDocumentDockTabsLayoutLeft(IDockable dockable) => SetDocumentDockTabsLayout(dockable, DocumentTabLayout.Left);

    /// <inheritdoc/>
    public void SetDocumentDockTabsLayoutTop(IDockable dockable) => SetDocumentDockTabsLayout(dockable, DocumentTabLayout.Top);

    /// <inheritdoc/>
    public void SetDocumentDockTabsLayoutRight(IDockable dockable) => SetDocumentDockTabsLayout(dockable, DocumentTabLayout.Right);

    /// <inheritdoc/>
    public virtual void SetDocumentDockLayoutMode(IDockable dockable, DocumentLayoutMode layoutMode)
    {
        if (dockable is IDocumentDock documentDock)
        {
            documentDock.LayoutMode = layoutMode;
        }
    }

    /// <inheritdoc/>
    public void SetDocumentDockLayoutModeTabbed(IDockable dockable) => SetDocumentDockLayoutMode(dockable, DocumentLayoutMode.Tabbed);

    /// <inheritdoc/>
    public void SetDocumentDockLayoutModeMdi(IDockable dockable) => SetDocumentDockLayoutMode(dockable, DocumentLayoutMode.Mdi);
    
    /// <inheritdoc/>
    public virtual void NewVerticalDocumentDock(IDockable dockable)
    {
        if (dockable.Owner is not IDock dock)
        {
            return;
        }

        var newDock = CreateDocumentDock();
        newDock.Title = nameof(IDocumentDock);
        newDock.VisibleDockables = CreateList<IDockable>();

        if (dock is IDocumentDock sourceDock && newDock is IDocumentDock targetDock)
        {
            targetDock.Id = sourceDock.Id;
            targetDock.CanCreateDocument = sourceDock.CanCreateDocument;
            targetDock.EnableWindowDrag = sourceDock.EnableWindowDrag;
            targetDock.LayoutMode = sourceDock.LayoutMode;

            if (sourceDock is IDocumentDockContent sdc && targetDock is IDocumentDockContent tdc)
            {
                tdc.DocumentTemplate = sdc.DocumentTemplate;
            }

            if (sourceDock is IItemsSourceDock sourceDocumentItemsDock
                && targetDock is IItemsSourceDock targetDocumentItemsDock)
            {
                targetDocumentItemsDock.DocumentItemContainerTheme = sourceDocumentItemsDock.DocumentItemContainerTheme;
                targetDocumentItemsDock.DocumentItemTemplateSelector = sourceDocumentItemsDock.DocumentItemTemplateSelector;
                targetDocumentItemsDock.CanUpdateItemsSourceOnUnregister = sourceDocumentItemsDock.CanUpdateItemsSourceOnUnregister;
            }

            if (sourceDock is IDocumentDockFactory sfd && targetDock is IDocumentDockFactory tfd)
            {
                tfd.DocumentFactory = sfd.DocumentFactory;
            }
        }

        SplitToDock(dock, newDock, DockOperation.Bottom);
        MoveDockable(dock, newDock, dockable, null);
    }

    /// <inheritdoc/>
    public virtual void HideDockable(IDockable dockable)
    {
        // As with removal, unpinning is cleanup rather than a pin command.
        if (IsDockablePinned(dockable)) PinDockableCore(dockable);

        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock is null)
        {
            return;
        }

        rootDock.HiddenDockables ??= CreateList<IDockable>();

        if (dockable.Owner is IDock owner && owner.VisibleDockables is not null)
        {
            RemoveVisibleDockable(owner, dockable);
            OnDockableRemoved(dockable);
            dockable.OriginalOwner = owner;

            // Clean up orphaned splitters that might have been created by hiding the dockable
            CleanupOrphanedSplitters(owner);
        }

        dockable.Owner = rootDock;
        rootDock.HiddenDockables.Add(dockable);
        UpdateDockingWindowStateRecursive(dockable);
        OnDockableHidden(dockable);
        CloseHiddenWindowHost(rootDock);
    }

    /// <inheritdoc/>
    public void HideDockable(string id)
    {
        var dockable = Find(d => d.Id == id).FirstOrDefault();
        if (dockable is not null)
        {
            HideDockable(dockable);
        }
    }

    /// <inheritdoc/>
    public virtual void RestoreDockable(IDockable dockable)
    {
        var rootDock = FindRoot(dockable, _ => true);
        if (rootDock?.HiddenDockables is null)
        {
            return;
        }

        if (!rootDock.HiddenDockables.Contains(dockable))
        {
            return;
        }

        rootDock.HiddenDockables.Remove(dockable);
        OnDockableRestored(dockable);

        if (dockable.OriginalOwner is IDock owner)
        {
            var ownerRoot = FindRoot(owner, _ => true);
            var wasEmpty = ownerRoot?.IsEmpty == true;

            AddVisibleDockable(owner, dockable);
            OnDockableAdded(dockable);
            dockable.Owner = owner;
            dockable.OriginalOwner = null;
            UpdateDockingWindowStateRecursive(dockable);

            if (wasEmpty)
            {
                PresentRestoredWindow(ownerRoot!);
            }
        }
        else
        {
            dockable.Owner = null;
            UpdateDockingWindowStateRecursive(dockable);
        }
    }

    /// <inheritdoc/>
    public IDockable? RestoreDockable(string id)
    {
        foreach (var rootDock in Find(d => d is IRootDock).OfType<IRootDock>())
        {
            // Find does not visit floating windows whose host was closed by HideDockable.
            var dockable = FindHiddenDockable(rootDock, id)
                           ?? rootDock.Windows?
                               .Select(window => window.Layout is { } layout ? FindHiddenDockable(layout, id) : null)
                               .FirstOrDefault(x => x is not null);
            if (dockable is not null)
            {
                RestoreDockable(dockable);
                return dockable;
            }
        }

        return null;
    }

    private static IDockable? FindHiddenDockable(IRootDock rootDock, string id)
    {
        return rootDock.HiddenDockables?.FirstOrDefault(x => x.Id == id);
    }

    /// <summary>
    /// Adds the dockable to the visible dockables list of the dock.
    /// </summary>
    protected void AddVisibleDockable(IDock dock, IDockable dockable)
    {
        if (dock.VisibleDockables == null)
        {
            dock.VisibleDockables = CreateList<IDockable>();
        }
        dock.VisibleDockables.Add(dockable);
        UpdateIsEmpty(dock);
    }

    /// <summary>
    /// Inserts the dockable to the visible dockables list of the dock at the specified index.
    /// </summary>
    protected void InsertVisibleDockable(IDock dock, int index, IDockable dockable)
    {
        if (dock.VisibleDockables == null)
        {
            dock.VisibleDockables = CreateList<IDockable>();
        }
        dock.VisibleDockables.Insert(index, dockable);
        UpdateIsEmpty(dock);
    }

    /// <summary>
    /// Removes the dockable from the visible dockables list of the dock.
    /// </summary>
    protected void RemoveVisibleDockable(IDock dock, IDockable dockable)
    {
        if (dock.VisibleDockables != null)
        {
            dock.VisibleDockables.Remove(dockable);
        }
        UpdateIsEmpty(dock);
    }

    /// <summary>
    /// Removes all visible dockable of the dock.
    /// </summary>
    protected void RemoveAllVisibleDockables(IDock dock)
    {
        if (dock.VisibleDockables != null)
        {
            if (dock.VisibleDockables.Count > 0)
            {
                dock.VisibleDockables.Clear();
            }
        }
        UpdateIsEmpty(dock);
    }

    /// <summary>
    /// Removes the dockable at the specified index from the visible dockables list of the dock.
    /// </summary>
    protected void RemoveVisibleDockableAt(IDock dock, int index)
    {
        if (dock.VisibleDockables != null)
        {
            dock.VisibleDockables.RemoveAt(index);
        }

        UpdateIsEmpty(dock);
    }

    private static bool IsDockableEmpty(IDockable? dockable)
    {
        return dockable is null
               || dockable is ISplitter
               || dockable is IDock { IsEmpty: true, IsCollapsable: true };
    }

    private static bool IsSplitViewDockEmpty(ISplitViewDock splitViewDock)
    {
        var visibleDockables = splitViewDock.VisibleDockables;
        if (visibleDockables is { Count: > 0 } &&
            visibleDockables.Any(dockable => !IsDockableEmpty(dockable)))
        {
            return false;
        }

        return IsSplitViewDockContentEmpty(splitViewDock);
    }

    private static bool IsSplitViewDockContentEmpty(ISplitViewDock splitViewDock)
    {
        return IsDockableEmpty(splitViewDock.PaneDockable)
               && IsDockableEmpty(splitViewDock.ContentDockable);
    }

    private void UpdateIsEmpty(IDock dock)
    {
        bool oldIsEmpty = dock.IsEmpty;
        var visibleDockables = dock.VisibleDockables;

        var newIsEmpty = dock switch
        {
            ISplitViewDock splitViewDock => IsSplitViewDockEmpty(splitViewDock),
            _ => visibleDockables == null
                 || visibleDockables.Count == 0
                 || visibleDockables.All(IsDockableEmpty)
        };

        if (oldIsEmpty != newIsEmpty)
        {
            dock.IsEmpty = newIsEmpty;
            if (dock.Owner is IDock parent)
            {
                UpdateIsEmpty(parent);
            }
        }

        UpdateOpenedDockablesCount(dock);
    }

    private void UpdateOpenedDockablesCount(IDockable dockable)
    {
        switch (dockable)
        {
            case IProportionalDock proportionalDock:
                proportionalDock.OpenedDockablesCount = proportionalDock.VisibleDockables?.Sum(x => (x as IDock)?.OpenedDockablesCount ?? 0) ?? 0;
                break;
            case IRootDock rootDock:
                rootDock.OpenedDockablesCount = rootDock.VisibleDockables?.Sum(x => (x as IDock)?.OpenedDockablesCount ?? 0) ?? 0;
                break;
            case IDock dock:
                dock.OpenedDockablesCount = 1;
                break;
            default:
                break;
        }

        if (dockable.Owner != null)
        {
            UpdateOpenedDockablesCount(dockable.Owner);
        }
    }
}
