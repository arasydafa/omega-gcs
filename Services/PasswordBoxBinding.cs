using System.Windows;
using System.Windows.Controls;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Two-way binding for <see cref="PasswordBox.Password"/>, which is intentionally not a
/// dependency property. The guard property prevents the control and the view model from
/// echoing changes back into each other.
/// </summary>
public static class PasswordBoxBinding
{
    public static readonly DependencyProperty BoundPasswordProperty =
        DependencyProperty.RegisterAttached(
            "BoundPassword",
            typeof(string),
            typeof(PasswordBoxBinding),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnBoundPasswordChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached(
            "IsUpdating",
            typeof(bool),
            typeof(PasswordBoxBinding),
            new PropertyMetadata(false));

    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached(
            "IsHooked",
            typeof(bool),
            typeof(PasswordBoxBinding),
            new PropertyMetadata(false));

    public static string GetBoundPassword(DependencyObject element)
        => (string)element.GetValue(BoundPasswordProperty);

    public static void SetBoundPassword(DependencyObject element, string value)
        => element.SetValue(BoundPasswordProperty, value);

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
            return;

        if (!(bool)box.GetValue(IsHookedProperty))
        {
            box.PasswordChanged += OnPasswordChanged;
            box.SetValue(IsHookedProperty, true);
        }

        if ((bool)box.GetValue(IsUpdatingProperty))
            return;

        string newPassword = e.NewValue as string ?? string.Empty;
        if (box.Password == newPassword)
            return;

        box.SetValue(IsUpdatingProperty, true);
        box.Password = newPassword;
        box.SetValue(IsUpdatingProperty, false);
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not PasswordBox box || (bool)box.GetValue(IsUpdatingProperty))
            return;

        box.SetValue(IsUpdatingProperty, true);
        SetBoundPassword(box, box.Password);
        box.SetValue(IsUpdatingProperty, false);
    }
}
