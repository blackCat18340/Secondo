using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using ScreenBridge.App;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void CheckDeckTransportSwitch(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = typeof(MainWindow);
        Type deviceType = type.GetNestedType("AdbDeviceInfo", BindingFlags.NonPublic)!;
        Type transportType = type.GetNestedType("DeviceTransport", BindingFlags.NonPublic)!;
        ConstructorInfo constructor = deviceType.GetConstructors().Single(c => c.GetParameters().Length > 2);
        object Device(string serial, string model, bool network)
        {
            object?[] args = constructor.GetParameters().Select(p => p.DefaultValue).ToArray();
            args[0] = serial; args[1] = model;
            args[7] = Enum.Parse(transportType, network ? "Network" : "Usb");
            args[10] = serial; args[11] = AndroidPairingService.PackagedVersionCode;
            return constructor.Invoke(args);
        }
        object wifi = Device("network:review-phone", "samsung SM-A715F", true);
        object usb = Device("review-usb-phone", "samsung SM-A715F", false);
        object tablet = Device("review-usb-tablet", "Tablet", false);
        var window = new MainWindow(true)
        { Left = -4000, Top = -4000, Width = 1120, Height = 800, ShowInTaskbar = false };
        int checks = 0;
        void Devices(params object[] devices)
        {
            Array array = Array.CreateInstance(deviceType, devices.Length);
            for (int i = 0; i < devices.Length; i++) array.SetValue(devices[i], i);
            type.GetField("_adbDevices", hidden)!.SetValue(window, array);
        }
        void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
            checks++;
        }
        string SelectedTransport() => type.GetField("_virtualDeckTransport", hidden)!.GetValue(window)!.ToString()!;
        string SelectedSerial(ComboBox combo) => combo.SelectedItem == null ? ""
            : (string)deviceType.GetProperty("Serial")!.GetValue(combo.SelectedItem)!;
        try
        {
            Devices(usb, tablet, wifi);
            var preference = (VirtualDeckPreference)type.GetField("_virtualDeckPreference", hidden)!.GetValue(window)!;
            type.GetField("_virtualDeckPreference", hidden)!.SetValue(window,
                preference with { Added = true, DeviceSerial = "network:review-phone" });
            window.Show(); Pump();
            Invoke(window, "OpenVirtualDeckSettingsPanel"); Pump();
            var combo = (ComboBox)window.FindName("VirtualDeckDeviceComboBox");
            var usbButton = (Button)window.FindName("VirtualDeckUsbTransportButton");
            var wifiButton = (Button)window.FindName("VirtualDeckNetworkTransportButton");
            Check(SelectedTransport() == "Network", "Opening must restore the saved Wi-Fi transport.");
            Check(SelectedSerial(combo) == "network:review-phone", "Opening must restore the saved device.");
            RenderWindow(Path.Combine(output, "wifi.png"), window, close: false);
            usbButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(SelectedTransport() == "Usb", "Clicking USB reverted to the saved Wi-Fi transport.");
            Check(combo.Items.Count == 2, "USB must list only the two USB devices.");
            combo.SelectedItem = combo.Items.Cast<object>().Single(d =>
                (string)deviceType.GetProperty("Serial")!.GetValue(d)! == "review-usb-tablet");
            Invoke(window, "PopulateVirtualDeckSettingsPanel"); Pump();
            Check(SelectedTransport() == "Usb", "Refresh must retain the user's transport.");
            Check(SelectedSerial(combo) == "review-usb-tablet", "Refresh must retain the user's chosen USB device.");
            var requested = (VirtualDeckPreference)Invoke(window, "ReadVirtualDeckSettingsPanel")!;
            Check(requested.DeviceSerial == "review-usb-tablet", "Apply must read the newly selected USB device.");
            RenderWindow(Path.Combine(output, "usb.png"), window, close: false);
            Devices(wifi);
            Invoke(window, "PopulateVirtualDeckSettingsPanel"); Pump();
            Check(SelectedTransport() == "Usb" && combo.Items.Count == 0,
                "An empty USB list must stay on USB rather than silently reverting to Wi-Fi.");
            Check(wifiButton.IsEnabled, "Wi-Fi must remain available when USB is empty.");
            RenderWindow(Path.Combine(output, "usb-empty.png"), window, close: false);
            wifiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check(SelectedTransport() == "Network" && SelectedSerial(combo) == "network:review-phone",
                "The user must be able to switch back to Wi-Fi.");
            Devices(usb, tablet, wifi);
            usbButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Invoke(window, "OpenVirtualDeckSettingsPanel"); Pump();
            Check(SelectedTransport() == "Network", "Reopening must restore saved settings, not an unsaved selection.");
            Devices(usb);
            Invoke(window, "OpenVirtualDeckSettingsPanel"); Pump();
            Check(SelectedTransport() == "Usb", "Initial opening must still fall back when the saved device is unavailable.");

            // The touchpad and display switches snapped back to the saved
            // phone's transport, so clicking the other side did nothing.
            string Field(string name) => type.GetField(name, hidden)!.GetValue(window)!.ToString()!;
            var touchpad = (TouchpadPreference)type.GetField("_touchpadPreference", hidden)!.GetValue(window)!;
            type.GetField("_touchpadPreference", hidden)!.SetValue(window,
                touchpad with { Added = true, DeviceSerial = "review-usb-phone" });
            Devices(usb, tablet);
            Invoke(window, "OpenTouchpadSettingsPanel"); Pump();
            Check(Field("_touchpadTransport") == "Usb", "Opening must restore the touchpad's saved USB transport.");
            ((Button)window.FindName("TouchpadNetworkTransportButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Invoke(window, "PopulateTouchpadSettingsPanel"); Pump();
            Check(Field("_touchpadTransport") == "Network", "Touchpad Wi-Fi must stick with no Wi-Fi phone yet.");

            type.GetField("_deviceTransport", hidden)!.SetValue(window, Enum.Parse(transportType, "Network"));
            type.GetField("_displayTransportChosen", hidden)!.SetValue(window, true);
            Invoke(window, "PopulateDeviceChoices", "review-usb-phone");
            Check(Field("_deviceTransport") == "Network", "A display transport picked by hand must survive a refresh.");
            Check(((Button)window.FindName("NetworkTransportButton")).IsEnabled
                && ((Button)window.FindName("UsbTransportButton")).IsEnabled, "Both display transports must stay clickable.");
            type.GetField("_displayTransportChosen", hidden)!.SetValue(window, false);
            Invoke(window, "PopulateDeviceChoices", "review-usb-phone");
            Check(Field("_deviceTransport") == "Usb", "Opening the display panel must still follow the saved phone.");
            Console.WriteLine($"PASS: {checks} Deck, touchpad and display transport checks; three production-window renders.");
        }
        finally { window.Close(); }
    }
}
