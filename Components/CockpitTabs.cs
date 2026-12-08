using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MeuFPS.Components;

public sealed class CockpitTabs : TabControl
{
    // The radio buttons expose selection. Expose the visible workspace directly
    // because the content-only template has no native tab headers.
    protected override AutomationPeer OnCreateAutomationPeer() =>
        new FrameworkElementAutomationPeer(this);
}
