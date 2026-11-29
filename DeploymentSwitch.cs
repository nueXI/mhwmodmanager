using System.Windows;
using System.Windows.Controls;

namespace Mhw;

// The committed library selection drives IsChecked. Mouse, Space and UI Automation
// all request the same reviewed change, including when the user cancels it.
public sealed class DeploymentSwitch : CheckBox
{
    public event RoutedEventHandler? Requested;
    protected override void OnToggle() => Requested?.Invoke(this, new RoutedEventArgs());
}
