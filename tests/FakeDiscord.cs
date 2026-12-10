using System;
using System.IO;

// TEST AMAÇLI: Discord.exe taklidi - aldığı komut satırı argümanlarını dosyaya yazar.
internal static class FakeDiscord
{
    private static void Main(string[] args)
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "discord-args.txt");
            File.WriteAllText(path, string.Join(" ", args));
        }
        catch { }
    }
}
