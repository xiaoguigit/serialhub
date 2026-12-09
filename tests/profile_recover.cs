// Verifies profile recovery: ports.json fallback, factory-default detection, .bak restore.
// Compiled with ui\Profiles.cs and run from a temp folder (Paths are relative to the exe).
using System;
using System.IO;
using SerialHubUi;

internal static class ProfileRecoverCheck
{
    [STAThread]
    private static int Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string logs = Path.Combine(root, "logs");
        string etc = Path.Combine(root, "etc");
        Directory.CreateDirectory(logs);
        Directory.CreateDirectory(etc);
        string ini = Path.Combine(etc, "serialhub.ini");
        string bak = ini + ".bak";
        var ports = Path.Combine(logs, "ports.json");

        File.WriteAllText(ports,
            "{\"version\":\"1.1.11\",\"ports\":[" +
            "{\"section\":\"com2\",\"name\":\"COM4\",\"serial\":\"COM4 115200 8n1\",\"tcp\":2102,\"web\":8081,\"running\":true}," +
            "{\"section\":\"com3\",\"name\":\"COM7\",\"serial\":\"COM7 115200 8n1\",\"tcp\":2103,\"web\":8082,\"running\":true}]}");

        // 1) 配置缺失 -> 从 ports.json 恢复
        if (File.Exists(ini)) File.Delete(ini);
        if (File.Exists(bak)) File.Delete(bak);
        var list = ProfileStore.Load();
        if (list.Count != 2 || list[0].Port != "COM4" || list[1].Port != "COM7" ||
            list[0].TcpPort != 2102 || list[1].WebPort != 8082 || !list[1].EnableWeb)
        {
            Console.Error.WriteLine("FAIL recover from ports.json: count={0}", list.Count);
            return 1;
        }
        if (!File.Exists(ini))
        {
            Console.Error.WriteLine("FAIL recovered config was not persisted");
            return 1;
        }
        Console.WriteLine("PASS recovered {0} profiles from logs\\ports.json", list.Count);

        // 2) 出厂默认配置 + 更完整的 ports.json -> 自动恢复
        File.WriteAllText(ini,
            "[hub]\ntoken=\nlast_tab=0\n\n[com1]\nname=COM1\nport=COM1\nbaud=115200\ndata=8\n" +
            "parity=n\nstop=1\nflow=none\ntcp_port=2101\nweb_port=8080\nslots=12\nenable_web=1\n");
        var again = ProfileStore.Load();
        if (again.Count != 2 || again[0].Port != "COM4")
        {
            Console.Error.WriteLine("FAIL factory-default recovery: count={0}", again.Count);
            return 1;
        }
        Console.WriteLine("PASS factory-default config replaced by the richer ports.json");

        // 3) 保存时生成 .bak；ini 丢失时从 .bak 恢复
        ProfileStore.Save(again);
        if (!File.Exists(bak))
        {
            Console.Error.WriteLine("FAIL save did not create a .bak");
            return 1;
        }
        File.Delete(ini);
        var restored = ProfileStore.Load();
        if (restored.Count != 2 || restored[0].TcpPort != 2102)
        {
            Console.Error.WriteLine("FAIL .bak restore: count={0}", restored.Count);
            return 1;
        }
        Console.WriteLine("PASS .bak backup and restore");

        // 4) [colors] 调色板解析与写回
        File.WriteAllText(ini,
            "[hub]\ntoken=\nlast_tab=0\n\n[colors]\nansi1=00FF00\n\n[com1]\nname=COM1\nport=COM1\n" +
            "baud=115200\ndata=8\nparity=n\nstop=1\nflow=none\ntcp_port=2101\nweb_port=8080\nslots=12\nenable_web=1\n");
        var withColors = ProfileStore.Load();
        if (HubConfig.AnsiHex[1] != "00FF00")
        {
            Console.Error.WriteLine("FAIL ansi config load: ansi1=" + HubConfig.AnsiHex[1]);
            return 1;
        }
        ProfileStore.Save(withColors);
        string saved = File.ReadAllText(ini);
        if (saved.IndexOf("ansi1=00FF00", StringComparison.Ordinal) < 0 ||
            saved.IndexOf("ansi0=000000", StringComparison.Ordinal) < 0)
        {
            Console.Error.WriteLine("FAIL ansi config save");
            return 1;
        }
        Console.WriteLine("PASS ANSI palette config load/save");
        return 0;
    }
}
