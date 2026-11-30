using System.Windows;
using System.Windows.Controls;

namespace Mhw;

// Keep the Fluent grid's scrolling, headers and selection template. Its Disabled
// storyboard paints the surface white even when the requested theme is dark.
public sealed class LibraryGrid : DataGrid
{
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("border") is FrameworkElement surface)
            VisualStateManager.SetCustomVisualStateManager(surface, new GridStates());
    }

    sealed class GridStates : VisualStateManager
    {
        protected override bool GoToStateCore(FrameworkElement control, FrameworkElement root,
            string stateName, VisualStateGroup group, VisualState state, bool transitions)
        {
            if (state == null || group == null) return false;
            if (stateName == "Disabled" && group.States.OfType<VisualState>().FirstOrDefault(s => s.Name == "Normal") is { } normal)
                return base.GoToStateCore(control,root,normal.Name,group,normal,false);
            return base.GoToStateCore(control,root,stateName,group,state,transitions);
        }
    }
}
