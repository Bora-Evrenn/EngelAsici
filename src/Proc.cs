using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace EngelAsici
{
    /// <summary>Harici süreç çalıştırma yardımcıları (netsh / PowerShell).</summary>
    public static class Proc
    {
        public static int Run(string fileName, string arguments, out string stdout, out string stderr, int timeoutMs)
        {
            stdout = string.Empty;
            stderr = string.Empty;

            ProcessStartInfo psi = new ProcessStartInfo(fileName, arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.WindowStyle = ProcessWindowStyle.Hidden;

            Process p = new Process();
            p.StartInfo = psi;

            object gate = new object();
            StringBuilder so = new StringBuilder();
            StringBuilder se = new StringBuilder();
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data != null) { lock (gate) so.AppendLine(e.Data); }
            };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data != null) { lock (gate) se.AppendLine(e.Data); }
            };

            int code = -1;
            try
            {
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                bool exited = p.WaitForExit(timeoutMs);
                if (!exited)
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(3000); } catch { }
                }
                else
                {
                    p.WaitForExit(); // asenkron okumaların bitmesini bekle
                }
                try { code = p.ExitCode; } catch { code = -1; }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
            }
            finally
            {
                lock (gate)
                {
                    stdout = so.ToString().Trim();
                    if (stderr.Length == 0) stderr = se.ToString().Trim();
                }
                try { p.Dispose(); } catch { }
            }
            return code;
        }

        /// <summary>PowerShell betiğini geçici dosyaya yazıp çalıştırır.</summary>
        public static string PowerShell(string script, int timeoutMs)
        {
            string path = Path.Combine(Path.GetTempPath(),
                "engelasici-" + Guid.NewGuid().ToString("N") + ".ps1");
            try
            {
                File.WriteAllText(path, script, new UTF8Encoding(true));
                string so, se;
                int code = Run("powershell.exe",
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + path + "\"",
                    out so, out se, timeoutMs);
                Log.Debug("PowerShell çıkış kodu: {0}", code);
                string combined = (so + Environment.NewLine + se).Trim();
                return combined;
            }
            catch (Exception ex)
            {
                Log.Error("PowerShell çalıştırılamadı: {0}", ex.Message);
                return ex.Message;
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    /// <summary>Yönetici (UAC) yetkisi yardımcıları.</summary>
    public static class Admin
    {
        public static bool IsElevated
        {
            get
            {
                try
                {
                    using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    {
                        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        // ---- yetkisiz (normal kullanıcı) başlatma: masaüstü kabuğunun (explorer) token'ı ile

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(IntPtr existing, uint access, IntPtr attributes,
                                                    int impersonationLevel, int tokenType, out IntPtr newToken);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential,
            CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct StartupInfo
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true,
            CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string applicationName,
            string commandLine, int creationFlags, IntPtr environment, string currentDirectory,
            ref StartupInfo startupInfo, out ProcessInformation processInformation);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>
        /// Programı yönetici YETKİSİ OLMADAN (normal kullanıcı olarak) başlatır. Yönetici olarak
        /// çalışan EngelAsici'den Process.Start ile açılan uygulamalar (Discord) da yönetici olur:
        /// sürükle-bırak, güncelleyici ve bildirimler bozulur. Başarısızsa false döner.
        /// </summary>
        public static bool StartUnelevated(string exePath, string arguments, string workingDirectory)
        {
            IntPtr shellProcess = IntPtr.Zero, shellToken = IntPtr.Zero, primary = IntPtr.Zero;
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero) return false;

                uint pid;
                GetWindowThreadProcessId(shell, out pid);
                if (pid == 0) return false;

                const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
                shellProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (shellProcess == IntPtr.Zero) return false;

                const uint TOKEN_DUPLICATE = 0x0002;
                if (!OpenProcessToken(shellProcess, TOKEN_DUPLICATE, out shellToken)) return false;

                const uint TOKEN_ACCESS = 0x0001 | 0x0002 | 0x0008 | 0x0080 | 0x0100; // assign, dup, query, adjust default, session
                if (!DuplicateTokenEx(shellToken, TOKEN_ACCESS, IntPtr.Zero, 2 /*Impersonation*/, 1 /*Primary*/, out primary))
                    return false;

                StartupInfo si = new StartupInfo();
                si.cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(StartupInfo));
                ProcessInformation pi;
                string commandLine = "\"" + exePath + "\"" + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments);

                if (!CreateProcessWithTokenW(primary, 0, exePath, commandLine, 0, IntPtr.Zero,
                                             workingDirectory, ref si, out pi))
                {
                    Log.Debug("Yetkisiz başlatma başarısız (hata {0})",
                        System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                    return false;
                }

                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug("Yetkisiz başlatma hatası: {0}", ex.Message);
                return false;
            }
            finally
            {
                if (primary != IntPtr.Zero) CloseHandle(primary);
                if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
                if (shellProcess != IntPtr.Zero) CloseHandle(shellProcess);
            }
        }

        /// <summary>Uygulamayı yönetici olarak yeniden başlatır (UAC istemi gösterilir).</summary>
        public static bool RelaunchElevated(string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Environment.GetCommandLineArgs()[0]);
                psi.Arguments = arguments ?? string.Empty;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Yönetici olarak yeniden başlatılamadı: {0}", ex.Message);
                return false;
            }
        }
    }
}
