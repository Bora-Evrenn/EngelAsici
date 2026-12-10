using System;
using System.IO;
using System.Text;

namespace EngelAsici
{
    /// <summary>
    /// Basit iş parçacığı güvenli günlükleyici. Hem GUI'ye (Message olayı) hem dosyaya yazar.
    /// </summary>
    public static class Log
    {
        private static readonly object Sync = new object();
        private static string _logFile;
        private static StreamWriter _writer;

        /// <summary>Her yeni satırda tetiklenir (GUI abone olur).</summary>
        public static event Action<string> Message;

        public static bool Verbose { get; set; }

        public static string DataDirectory
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "EngelAsici");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string LogFilePath
        {
            get
            {
                if (_logFile == null) _logFile = Path.Combine(DataDirectory, "engelasici.log");
                return _logFile;
            }
        }

        public static void Info(string format, params object[] args)
        {
            Write("BILGI", string.Format(format, args));
        }

        public static void Warn(string format, params object[] args)
        {
            Write("UYARI", string.Format(format, args));
        }

        public static void Error(string format, params object[] args)
        {
            Write("HATA ", string.Format(format, args));
        }

        public static void Debug(string format, params object[] args)
        {
            if (!Verbose) return;
            Write("DEBUG", string.Format(format, args));
        }

        private static void Write(string level, string text)
        {
            string line = string.Format("{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}", DateTime.Now, level, text);

            lock (Sync)
            {
                try
                {
                    // Dosya açık tutulur (eskiden her satırda aç/kapat yapılıyordu; ayrıntılı
                    // günlükte ağ iş parçacıkları bu kilitte bekliyordu).
                    if (_writer == null || _writer.BaseStream.Length > 2 * 1024 * 1024)
                    {
                        bool rotate = _writer != null ||
                                      (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024);
                        if (_writer != null) { try { _writer.Dispose(); } catch { } _writer = null; }
                        FileStream fs = new FileStream(LogFilePath, rotate ? FileMode.Create : FileMode.Append,
                                                       FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                        _writer = new StreamWriter(fs, new UTF8Encoding(false));
                        _writer.AutoFlush = true;
                    }
                    _writer.WriteLine(line);
                }
                catch
                {
                    // Günlük yazılamıyorsa sessizce devam et.
                    if (_writer != null) { try { _writer.Dispose(); } catch { } _writer = null; }
                }
            }

            Action<string> handler = Message;
            if (handler != null)
            {
                try { handler(line); }
                catch { }
            }
        }
    }
}
