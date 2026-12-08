using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace AdbMirrorStudio.App;

public sealed partial class StudioDropDown : DependencyObject
{
    public static readonly DependencyProperty InAppProperty = DependencyProperty.RegisterAttached(
        "InApp", typeof(bool), typeof(StudioDropDown), new PropertyMetadata(false, Changed));

    public static bool GetInApp(DependencyObject target) => (bool)target.GetValue(InAppProperty);
    public static void SetInApp(DependencyObject target, bool value) => target.SetValue(InAppProperty, value);

    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not ComboBox box) return;
        box.Loaded -= Prepare;
        if ((bool)args.NewValue) box.Loaded += Prepare;
    }

    private static void Prepare(object sender, RoutedEventArgs args)
    {
        // A separate popup window cannot sample the parent dialog with CreateBackdropBrush.
        if (sender is ComboBox box && VisualTreeHelper.GetChildrenCount(box) > 0 &&
            VisualTreeHelper.GetChild(box, 0) is FrameworkElement root &&
            root.FindName("Popup") is Popup { IsOpen: false } popup)
            popup.ShouldConstrainToRootBounds = true;
    }
}
