using System.Windows;
using System.Windows.Automation.Peers;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Raises the UI Automation live-region event when the bound text changes. Setting
/// <c>AutomationProperties.LiveSetting</c> alone tells a screen reader that the element is
/// a live region, but WPF still needs this event for a change to be announced.
/// </summary>
public static class LiveRegion
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached(
            "Text",
            typeof(string),
            typeof(LiveRegion),
            new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject element)
        => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value)
        => element.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || string.IsNullOrWhiteSpace(e.NewValue as string))
            return;

        AutomationPeer? peer = UIElementAutomationPeer.FromElement(element)
            ?? UIElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
