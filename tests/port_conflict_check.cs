using System;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Forms;
using SerialHubUi;

internal static class PortConflictCheck
{
    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var form = new MainForm();
        try
        {
            var p = new Profile();
            p.Section = "tt";
            p.Port = "COM99";
            p.TcpPort = port;
            p.EnableWeb = false;

            var conflict = typeof(MainForm).GetMethod("PortConflict", BindingFlags.NonPublic | BindingFlags.Instance);
            string msg = (string)conflict.Invoke(form, new object[] { p });
            if (msg == null || msg.IndexOf(port.ToString(), StringComparison.Ordinal) < 0)
            {
                Console.Error.WriteLine("FAIL port conflict not detected: " + (msg ?? "null"));
                return 1;
            }
            Console.WriteLine("PASS port conflict detected: " + msg);

            var present = typeof(MainForm).GetMethod("PortPresent", BindingFlags.NonPublic | BindingFlags.Static);
            bool missing = (bool)present.Invoke(null, new object[] { new string[] { "COM1" }, "COM99" });
            bool found = (bool)present.Invoke(null, new object[] { new string[] { "COM1" }, "COM1" });
            if (missing || !found)
            {
                Console.Error.WriteLine("FAIL COM presence check: missing={0} found={1}", missing, found);
                return 1;
            }
            Console.WriteLine("PASS COM presence check: missing COM99 detected, COM1 accepted");
            return 0;
        }
        finally
        {
            form.Close();
            listener.Stop();
        }
    }
}
