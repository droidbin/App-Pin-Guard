using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Setup
{
    private static readonly byte[] Marker = System.Text.Encoding.ASCII.GetBytes("WAPZIP01");
    private const string AppName = "Windows App Protector";
    private const string AppVersion = "2.2.0";
    private const string ExeName = "WindowsAppProtector.WinUI.exe";
    private const string ServiceExeName = "WindowsAppProtector.Service.exe";
    private const string ServiceName = "WindowsAppProtectorService";
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WindowsAppProtector";
    private const string StagingPrefix = "WindowsAppProtector.Setup";
    private const string UpdateStagingPrefix = "WindowsAppProtector.Update";
    private const int DialogResultYes = 6;
    private const uint MessageBoxInformation = 0x00000040;
    private const uint MessageBoxError = 0x00000010;
    private const uint MessageBoxQuestionYesNo = 0x00000024;

    [STAThread]
    private static int Main(string[] args)
    {
        string stagingDir = null;
        try
        {
            if (!IsAdministrator())
            {
                RelaunchAsAdmin(args);
                return 0;
            }

            string programFilesDir = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string installDir = ResolveInstallDirectory(args, programFilesDir);
            string dataDir = WapPaths.Root;

            // Nothing on the system changes before the user has seen what will change and agreed.
            if (!HasFlag(args, "--accept-terms") && !HasFlag(args, "--silent") && !ConfirmInstall(installDir))
            {
                return 0;
            }

            // Validate and unpack the new payload before removing a working installation.
            // The payload is unpacked, test-run and copied from here with administrator rights, so it must not be
            // the user's %TEMP%: unelevated code in the same account could swap a file in between.
            SecureStaging.DeleteStale(StagingPrefix, null);
            // Earlier in-app update downloads, except the one this Setup.exe may be running from.
            SecureStaging.DeleteStale(UpdateStagingPrefix, Assembly.GetExecutingAssembly().Location);
            stagingDir = SecureStaging.CreateDirectory(StagingPrefix);
            string zipPath = Path.Combine(stagingDir, "payload.zip");
            string payloadDir = Path.Combine(stagingDir, "payload");
            ExtractEmbeddedPayload(zipPath);
            ZipFile.ExtractToDirectory(zipPath, payloadDir);
            foreach (string requiredFile in new[] { ExeName, "WindowsAppProtector.WinUI.dll", ServiceExeName,
                "WindowsAppProtector.Gate.exe", "WindowsAppProtector.WindowAgent.exe", "Pretendard-Regular.otf" })
            {
                if (!File.Exists(Path.Combine(payloadDir, requiredFile)))
                {
                    throw new InvalidDataException(UiLanguage.T("설치 파일에 필요한 구성 요소가 없습니다: ", "The installer is missing a required component: ") + requiredFile);
                }
            }

            VerifyPayloadLaunch(payloadDir);
            var previousInstallDirs = FindPreviousInstallDirectories(programFilesDir, installDir);
            foreach (string previousDir in previousInstallDirs)
            {
                ValidateInstallDirectoryRemoval(previousDir);
            }

            WaitForUpdateSourceProcess(args);
            StopAndDeleteService();
            CleanupOldProcesses();
            // The IFEO rules are left in place on purpose: an update must not open a window in which protected
            // apps start unchecked. The new service re-applies them as soon as it starts; only uninstall removes them.
            foreach (string previousDir in previousInstallDirs)
            {
                if (!string.Equals(previousDir, installDir, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteDirectoryIfExists(previousDir);
                }
                else
                {
                    CleanDirectoryContents(previousDir);
                }
            }
            RemovePreviousInstallRegistration();

            Directory.CreateDirectory(installDir);
            Directory.CreateDirectory(dataDir);
            SecureDataDirectory(dataDir);
            // policy.json, secrets.json and ui.json are created by the service/UI (an existing config.json from
            // an older install is migrated by whichever of them starts first).

            CopyPayloadDirectory(payloadDir, installDir);

            string targetPath = Path.Combine(installDir, ExeName);
            // The Start Menu entry is what makes the app searchable after it is closed, so it is always created;
            // only the desktop shortcut is optional.
            string startMenuPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
            CreateShortcut(Path.Combine(startMenuPrograms, ProductBrand.Name + ".lnk"), targetPath, installDir);
            if (AskCreateShortcuts())
            {
                CreateShortcut(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), ProductBrand.Name + ".lnk"),
                    targetPath,
                    installDir);
            }

            WriteUninstaller(installDir);
            CreateShortcut(Path.Combine(startMenuPrograms, ProductBrand.Name + " Uninstall.lnk"),
                Path.Combine(installDir, "Uninstall.bat"), installDir);

            TryWriteUninstallRegistry(installDir);
            InstallAndStartService(Path.Combine(installDir, ServiceExeName));

            MessageBoxW(IntPtr.Zero, "\uC124\uCE58\uAC00 \uC644\uB8CC\uB418\uC5C8\uC2B5\uB2C8\uB2E4.", ProductBrand.Name, MessageBoxInformation);
            Process.Start(new ProcessStartInfo
            {
                FileName = targetPath,
                WorkingDirectory = installDir,
                UseShellExecute = true
            });
            return 0;
        }
        catch (Exception ex)
        {
            string detail = ex.InnerException != null ? "\n\n" + UiLanguage.T("세부 정보:", "Details:") + "\n" + ex.InnerException.Message : "";
            MessageBoxW(IntPtr.Zero, UiLanguage.T("설치 실패:", "Installation failed:") + "\n" + ex.Message + detail, ProductBrand.Name, MessageBoxError);
            return 1;
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    private static void VerifyPayloadLaunch(string payloadDir)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(payloadDir, ExeName),
            Arguments = "--verify-install",
            WorkingDirectory = payloadDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.EnvironmentVariables["DOTNET_DISABLE_GUI_ERRORS"] = "1";
        using (var process = Process.Start(startInfo))
        {
            if (process == null)
                throw new InvalidOperationException(UiLanguage.T("앱 실행 확인을 시작하지 못했습니다.", "The launch check could not be started."));
            if (!process.WaitForExit(20000))
            {
                process.Kill();
                process.WaitForExit(5000);
                throw new InvalidOperationException(UiLanguage.T("앱 실행 확인 시간이 초과되었습니다. 기존 버전은 유지됩니다.", "The launch check timed out. Your existing version is unchanged."));
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException(UiLanguage.T("앱 실행 확인에 실패했습니다 (0x", "The launch check failed (0x") + process.ExitCode.ToString("X8") + UiLanguage.T("). 기존 버전은 유지됩니다.", "). Your existing version is unchanged."));
        }
    }

    private static bool IsAdministrator()
    {
        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    private static void RelaunchAsAdmin(string[] args)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = Assembly.GetExecutingAssembly().Location,
            Arguments = string.Join(" ", args.Select(QuoteArgument)),
            UseShellExecute = true,
            Verb = "runas"
        });
    }

    private static void CleanupOldProcesses()
    {
        foreach (string imageName in new[] { ExeName, ServiceExeName, "WindowsAppProtector.exe", "WindowsAppProtector-1.6.0.exe" })
        {
            RunHidden("taskkill.exe", "/IM \"" + imageName + "\" /F /T");
        }

        int currentProcessId = Process.GetCurrentProcess().Id;
        foreach (string name in new[] { "WindowsAppProtector.WinUI", "WindowsAppProtector.Service", "WindowsAppProtector", "WindowsAppProtector-1.6.0" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (process.Id == currentProcessId)
                    {
                        continue;
                    }

                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch
                {
                }
            }
        }
    }

    private static void WaitForUpdateSourceProcess(string[] args)
    {
        int processId = ReadUpdateProcessId(args);
        if (processId <= 0 || processId == Process.GetCurrentProcess().Id)
        {
            return;
        }

        try
        {
            using (var process = Process.GetProcessById(processId))
            {
                if (!process.WaitForExit(15000))
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
            }
        }
        catch
        {
        }
    }

    private static int ReadUpdateProcessId(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            int parsedValue;
            if (arg.StartsWith("--update-pid=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg.Substring("--update-pid=".Length), out parsedValue))
            {
                return parsedValue;
            }

            if (string.Equals(arg, "--update-pid", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < args.Length &&
                int.TryParse(args[i + 1], out parsedValue))
            {
                return parsedValue;
            }
        }

        return 0;
    }

    private static string ResolveInstallDirectory(string[] args, string programFilesDir)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.StartsWith("--install-dir=", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeInstallDirectory(arg.Substring("--install-dir=".Length), programFilesDir);
            }

            if (string.Equals(arg, "--install-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return NormalizeInstallDirectory(args[i + 1], programFilesDir);
            }
        }

        return Path.Combine(programFilesDir, AppName);
    }

    private static string NormalizeInstallDirectory(string value, string programFilesDir)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Path.Combine(programFilesDir, AppName);
        }

        return Path.GetFullPath(value.Trim().Trim('"'));
    }

    private static string QuoteArgument(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }

        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static void InstallAndStartService(string servicePath)
    {
        if (!File.Exists(servicePath))
        {
            return;
        }

        RunHidden("sc.exe", "create " + ServiceName + " binPath= \"" + servicePath + "\" start= auto DisplayName= \"" + ProductBrand.Name + " Service\"");
        RunHidden("sc.exe", "failure " + ServiceName + " reset= 60 actions= restart/5000/restart/5000/restart/5000");
        RunHidden("sc.exe", "failureflag " + ServiceName + " 1");
        // Last: after this, reconfiguring the service needs the rights to be restored first.
        RunHidden("sc.exe", "sdset " + ServiceName + " \"" + WapSecurity.ServiceSddlHardened + "\"");
        RunHidden("sc.exe", "start " + ServiceName);
    }

    private static void StopAndDeleteService()
    {
        // A hardened service (WapSecurity) refuses stop and delete until the rights are given back.
        RunHidden("sc.exe", "sdset " + ServiceName + " \"" + WapSecurity.ServiceSddlRestored + "\"");
        RunHidden("sc.exe", "stop " + ServiceName);
        RunHidden("sc.exe", "delete " + ServiceName);
    }

    private static void RunHidden(string fileName, string arguments)
    {
        try
        {
            using (var process = Process.Start(new ProcessStartInfo
            {
                // By full path: a bare name is looked up next to Setup.exe (often Downloads) before System32.
                FileName = Path.Combine(Environment.SystemDirectory, fileName),
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            }))
            {
                if (process != null)
                {
                    process.WaitForExit(10000);
                }
            }
        }
        catch
        {
        }
    }

    private static void SecureDataDirectory(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("\uC124\uC815 \uD3F4\uB354\uAC00 \uC2EC\uBCFC\uB9AD \uB610\uB294 \uC7AC\uBD84\uC11D \uD56D\uBAA9\uC785\uB2C8\uB2E4.");
        }

        var targets = new List<string> { path };
        var pendingDirectories = new Queue<string>();
        pendingDirectories.Enqueue(path);
        while (pendingDirectories.Count > 0)
        {
            var directory = pendingDirectories.Dequeue();
            foreach (var entry in Directory.GetFileSystemEntries(directory))
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("\uC124\uC815 \uD3F4\uB354\uC5D0 \uC2EC\uBCFC\uB9AD \uB610\uB294 \uC7AC\uBD84\uC11D \uD56D\uBAA9\uC774 \uC788\uC5B4 \uAD8C\uD55C\uC744 \uC548\uC804\uD558\uAC8C \uC81C\uD55C\uD560 \uC218 \uC5C6\uC2B5\uB2C8\uB2E4.");
                }

                targets.Add(entry);
                if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Enqueue(entry);
                }
            }
        }

        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        foreach (var target in targets)
        {
            var isDirectory = (File.GetAttributes(target) & FileAttributes.Directory) != 0;
            FileSystemSecurity security = isDirectory
                ? (FileSystemSecurity)new DirectoryInfo(target).GetAccessControl(AccessControlSections.Access)
                : new FileInfo(target).GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(true, false);
            var rules = security.GetAccessRules(true, false, typeof(SecurityIdentifier));
            foreach (FileSystemAccessRule rule in rules)
            {
                if (!rule.IdentityReference.Equals(administrators) && !rule.IdentityReference.Equals(system))
                {
                    security.RemoveAccessRuleSpecific(rule);
                }
            }

            var inheritance = isDirectory
                ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
                : InheritanceFlags.None;
            security.SetAccessRule(new FileSystemAccessRule(
                administrators,
                FileSystemRights.FullControl,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.SetAccessRule(new FileSystemAccessRule(
                system,
                FileSystemRights.FullControl,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));

            if (isDirectory)
            {
                new DirectoryInfo(target).SetAccessControl((DirectorySecurity)security);
            }
            else
            {
                new FileInfo(target).SetAccessControl((FileSecurity)security);
            }
        }
    }

    private static void ExtractEmbeddedPayload(string zipPath)
    {
        string self = Assembly.GetExecutingAssembly().Location;
        byte[] allBytes = File.ReadAllBytes(self);
        if (allBytes.Length < Marker.Length + sizeof(long))
        {
            throw new InvalidOperationException("\uC124\uCE58 \uD398\uC774\uB85C\uB4DC\uAC00 \uC5C6\uC2B5\uB2C8\uB2E4.");
        }

        // A code-signed Setup.exe carries its Authenticode certificate table after the payload; the payload ends where
        // that table starts (Authenticode pads the data before the table to 8 bytes).
        int payloadEnd = FindPayloadEnd(allBytes);
        int markerOffset = -1;
        for (int padding = 0; padding < 8 && markerOffset < 0; padding++)
        {
            int candidate = payloadEnd - padding - Marker.Length;
            if (candidate < sizeof(long)) break;
            bool match = true;
            for (int i = 0; i < Marker.Length && match; i++)
            {
                match = allBytes[candidate + i] == Marker[i];
            }
            if (match) markerOffset = candidate;
        }
        if (markerOffset < 0)
        {
            throw new InvalidOperationException("\uC124\uCE58 \uD398\uC774\uB85C\uB4DC \uB9C8\uCEE4\uB97C \uCC3E\uC744 \uC218 \uC5C6\uC2B5\uB2C8\uB2E4.");
        }

        long zipLength = BitConverter.ToInt64(allBytes, markerOffset - sizeof(long));
        long zipOffset = markerOffset - sizeof(long) - zipLength;
        if (zipOffset < 0 || zipLength <= 0)
        {
            throw new InvalidOperationException("\uC124\uCE58 \uD398\uC774\uB85C\uB4DC\uAC00 \uC190\uC0C1\uB418\uC5C8\uC2B5\uB2C8\uB2E4.");
        }

        using (var source = new MemoryStream(allBytes, (int)zipOffset, (int)zipLength))
        using (var output = File.Create(zipPath))
        {
            source.CopyTo(output);
        }
    }

    // Start of the Authenticode certificate table (PE data directory 4), or the file length when the file is unsigned.
    private static int FindPayloadEnd(byte[] bytes)
    {
        try
        {
            int peHeader = BitConverter.ToInt32(bytes, 0x3C);
            if (peHeader <= 0 || peHeader + 24 > bytes.Length || BitConverter.ToUInt32(bytes, peHeader) != 0x00004550) return bytes.Length;
            int optional = peHeader + 24;
            ushort magic = BitConverter.ToUInt16(bytes, optional);
            int directories = optional + (magic == 0x20B ? 112 : 96);
            int certEntry = directories + 4 * 8;
            if (certEntry + 8 > bytes.Length) return bytes.Length;
            uint offset = BitConverter.ToUInt32(bytes, certEntry);
            uint size = BitConverter.ToUInt32(bytes, certEntry + 4);
            if (offset == 0 || size == 0 || (long)offset + size > bytes.Length) return bytes.Length;
            return (int)offset;
        }
        catch (ArgumentException)
        {
            return bytes.Length;
        }
    }

    private static bool HasFlag(string[] args, string flag)
    {
        if (args == null) return false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string TermsSummary()
    {
        if (UiLanguage.IsKorean)
        {
            return
                "[1. 시스템 변경 안내]\r\n" +
                "• 실행 중인 이전 버전을 종료하고 제거합니다 (PIN·설정·보호 앱 목록은 보존됩니다).\r\n" +
                "• 자동 시작되는 Windows 서비스(WindowsAppProtectorService)를 등록합니다.\r\n" +
                "• 보호 목록에 등록한 앱의 실행을 제어하기 위해 레지스트리(IFEO) 규칙을 관리합니다.\r\n" +
                "• 시작 메뉴 바로가기와 Windows 앱 제거 목록을 등록하며, 설정 > 앱에서 언제든 제거할 수 있습니다.\r\n\r\n" +
                "[2. 개인정보 및 보안 안내]\r\n" +
                "• PIN 해시와 설정은 이 PC의 로컬 폴더에만 저장되며 개발자나 외부 서버로 전송되지 않습니다.\r\n" +
                "• 네트워크 통신은 GitHub Releases에서 업데이트를 확인하고 내려받는 용도로만 사용됩니다.\r\n" +
                "• 현재 배포본은 코드 서명이 없는 오픈 소스 빌드입니다.\r\n\r\n" +
                "[3. GPL-3.0-or-later (GNU General Public License v3.0 or later, 무보증 / AS-IS)]\r\n";
        }
        return
            "[1. System changes]\r\n" +
            "\u2022 Closes and removes any running earlier version (your PIN, settings and protected app list are kept).\r\n" +
            "\u2022 Registers an auto-start Windows service (WindowsAppProtectorService).\r\n" +
            "\u2022 Manages registry (IFEO) rules so the apps on your protected list can be controlled.\r\n" +
            "\u2022 Adds a Start menu shortcut and a Windows installed-apps entry; you can remove it any time in Settings > Apps.\r\n\r\n" +
            "[2. Privacy and security]\r\n" +
            "\u2022 Your PIN hash and settings stay in a local folder on this PC and are never sent to the developer or any outside server.\r\n" +
            "\u2022 The network is used only to check for and download updates from GitHub Releases.\r\n" +
            "\u2022 This release is an open-source build without a code signature.\r\n\r\n" +
            "[3. GPL-3.0-or-later (GNU General Public License v3.0 or later, no warranty / AS-IS)]\r\n";
    }

    private static bool ConfirmInstall(string installDir)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using (var form = new Form())
        {
            form.Text = ProductBrand.Name + " " + AppVersion + UiLanguage.T(" 설치 — 약관 및 라이선스 동의", " Setup — Terms and License");
            form.StartPosition = FormStartPosition.CenterScreen;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ShowInTaskbar = true;
            form.ClientSize = new Size(560, 440);
            form.Font = new Font("Segoe UI", 9.5f);

            var titleLabel = new Label
            {
                Text = ProductBrand.Name + " " + AppVersion + " (" + ProductBrand.Studio + ")",
                Font = new Font("Segoe UI", 12f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(20, 16)
            };

            var subtitleLabel = new Label
            {
                Text = UiLanguage.T("설치 위치: ", "Install location: ") + installDir,
                AutoSize = true,
                MaximumSize = new Size(520, 0),
                Location = new Point(20, 44)
            };

            var termsBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BackColor = SystemColors.Window,
                Location = new Point(20, 72),
                Size = new Size(520, 276),
                Text =
                    TermsSummary() +
                    "Copyright (c) 2026 Blofinder Studio (LEE HYEONGBIN)\r\n\r\n" +
                    "App PIN Guard is free software: you can redistribute it and/or modify it under the terms of the GNU " +
                    "General Public License as published by the Free Software Foundation, either version 3 of the License, " +
                    "or (at your option) any later version. (SPDX-License-Identifier: GPL-3.0-or-later)\r\n\r\n" +
                    "App PIN Guard is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even " +
                    "the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public " +
                    "License for more details. The full text is in the LICENSE file in the install folder and at " +
                    "https://www.gnu.org/licenses/gpl-3.0.html.\r\n\r\n" +
                    "Source code: https://github.com/droidbin/App-Pin-Guard\r\n" +
                    "Commercial / dual-licensing inquiries (including the Microsoft Store edition): hello@blofinder.com"
            };

            var agreeCheck = new CheckBox
            {
                Text = UiLanguage.T("위 약관 및 GPL-3.0-or-later 라이선스 내용에 동의합니다.", "I agree to the terms above and the GPL-3.0-or-later license."),
                AutoSize = true,
                Location = new Point(20, 360)
            };

            var installButton = new Button
            {
                Text = UiLanguage.T("설치", "Install"),
                Enabled = false,
                DialogResult = DialogResult.OK,
                Size = new Size(96, 30),
                Location = new Point(340, 396)
            };

            var cancelButton = new Button
            {
                Text = UiLanguage.T("취소", "Cancel"),
                DialogResult = DialogResult.Cancel,
                Size = new Size(96, 30),
                Location = new Point(444, 396)
            };

            agreeCheck.CheckedChanged += delegate { installButton.Enabled = agreeCheck.Checked; };

            form.AcceptButton = installButton;
            form.CancelButton = cancelButton;
            form.Controls.Add(titleLabel);
            form.Controls.Add(subtitleLabel);
            form.Controls.Add(termsBox);
            form.Controls.Add(agreeCheck);
            form.Controls.Add(installButton);
            form.Controls.Add(cancelButton);

            return form.ShowDialog() == DialogResult.OK && agreeCheck.Checked;
        }
    }

    private static bool AskCreateShortcuts()
    {
        int result = MessageBoxW(
            IntPtr.Zero,
            "\uBC14\uD0D5\uD654\uBA74 \uBC14\uB85C\uAC00\uAE30\uB97C \uC0DD\uC131\uD558\uC2DC\uACA0\uC2B5\uB2C8\uAE4C?",
            ProductBrand.Name,
            MessageBoxQuestionYesNo);

        return result == DialogResultYes;
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory)
    {
        string parent = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            return;
        }

        dynamic shell = Activator.CreateInstance(shellType);
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = workingDirectory;
        shortcut.IconLocation = targetPath;
        shortcut.Save();
    }

    private static void WriteUninstaller(string installDir)
    {
        string uninstallPath = Path.Combine(installDir, "Uninstall.bat");
        File.WriteAllText(
            uninstallPath,
            "@echo off\r\n" +
            "setlocal\r\n" +
            "\r\n" +
            "net session >nul 2>&1\r\n" +
            "if errorlevel 1 (\r\n" +
            "  powershell -NoProfile -ExecutionPolicy Bypass -Command \"Start-Process -FilePath '%~f0' -Verb RunAs\"\r\n" +
            "  exit /b\r\n" +
            ")\r\n" +
            // Nothing is touched until the PIN is verified. Any failure, a missing service exe included, stops here.
            "\"%~dp0WindowsAppProtector.Service.exe\" --uninstall-verify\r\n" +
            "if errorlevel 1 (\r\n" +
            "  echo Uninstall cancelled. " + ProductBrand.Name + " was not changed.\r\n" +
            "  pause\r\n" +
            "  exit /b 1\r\n" +
            ")\r\n" +
            // Unlock everything and wait until the service has applied it (the agent restores hidden windows),
            // then tell the window agents to exit. Rules and data are removed only after that.
            "\"%~dp0WindowsAppProtector.Service.exe\" --uninstall-prepare >nul 2>&1\r\n" +
            "sc sdset WindowsAppProtectorService \"" + WapSecurity.ServiceSddlRestored + "\" >nul 2>&1\r\n" +
            "sc stop WindowsAppProtectorService >nul 2>&1\r\n" +
            "sc delete WindowsAppProtectorService >nul 2>&1\r\n" +
            "taskkill /IM WindowsAppProtector.WinUI.exe /F >nul 2>&1\r\n" +
            "taskkill /IM WindowsAppProtector.Service.exe /F >nul 2>&1\r\n" +
            "taskkill /IM WindowsAppProtector.WindowAgent.exe /F >nul 2>&1\r\n" +
            "timeout /t 1 /nobreak >nul 2>&1\r\n" +
            "schtasks /Delete /TN \"Windows App Protector\" /F >nul 2>&1\r\n" +
            "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v \"Windows App Protector\" /f >nul 2>&1\r\n" +
            "powershell -NoProfile -ExecutionPolicy Bypass -Command \"$root='HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Image File Execution Options'; Get-ChildItem -LiteralPath $root | ForEach-Object { $key=$_; if ($key.GetValue('WindowsAppProtectorManaged') -eq '1') { Get-ChildItem -LiteralPath $key.PSPath | Where-Object { $_.PSChildName -like 'WAP.Launch.*' -and $_.GetValue('WindowsAppProtectorManaged') -eq '1' -and $_.SubKeyCount -eq 0 } | Remove-Item -Force; foreach ($name in 'Debugger','WindowsAppProtectorManaged') { Remove-ItemProperty -LiteralPath $key.PSPath -Name $name -ErrorAction SilentlyContinue }; if ($key.SubKeyCount -eq 0) { Remove-ItemProperty -LiteralPath $key.PSPath -Name UseFilter -ErrorAction SilentlyContinue; if ($key.ValueCount -eq 0) { Remove-Item -LiteralPath $key.PSPath -Force } } } }\"\r\n" +
            "rmdir /s /q \"%ProgramData%\\Windows App Protector\" >nul 2>&1\r\n" +
            "rmdir /s /q \"%AppData%\\WindowsAppProtector.WinUI\" >nul 2>&1\r\n" +
            "rmdir /s /q \"%AppData%\\WindowsAppProtector\" >nul 2>&1\r\n" +
            "rmdir /s /q \"%LocalAppData%\\WindowsAppProtector.WinUI\" >nul 2>&1\r\n" +
            "del \"%PUBLIC%\\Desktop\\Windows App Protector.lnk\" >nul 2>&1\r\n" +
            "del \"%ProgramData%\\Microsoft\\Windows\\Start Menu\\Programs\\Windows App Protector.lnk\" >nul 2>&1\r\n" +
            "del \"%ProgramData%\\Microsoft\\Windows\\Start Menu\\Programs\\Windows App Protector Uninstall.lnk\" >nul 2>&1\r\n" +
            "del \"%PUBLIC%\\Desktop\\" + ProductBrand.Name + ".lnk\" >nul 2>&1\r\n" +
            "del \"%ProgramData%\\Microsoft\\Windows\\Start Menu\\Programs\\" + ProductBrand.Name + ".lnk\" >nul 2>&1\r\n" +
            "del \"%ProgramData%\\Microsoft\\Windows\\Start Menu\\Programs\\" + ProductBrand.Name + " Uninstall.lnk\" >nul 2>&1\r\n" +
            "reg delete \"HKLM\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\WindowsAppProtector\" /f >nul 2>&1\r\n" +
            "rmdir /s /q \"" + installDir + "\" >nul 2>&1\r\n" +
            "echo " + ProductBrand.Name + " has been removed.\r\n" +
            "pause\r\n",
            System.Text.Encoding.ASCII);
    }

    private static void TryWriteUninstallRegistry(string installDir)
    {
        try
        {
            using (var localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = localMachine.CreateSubKey(UninstallRegistryPath, true))
            {
                if (key == null)
                {
                    return;
                }

                // Apps list: tag prerelease builds, e.g. "App PIN Guard (Beta 7)". AppName stays the install/data folder id.
                int betaMarker = AppVersion.IndexOf("-beta.", StringComparison.OrdinalIgnoreCase);
                key.SetValue("DisplayName", betaMarker < 0
                    ? ProductBrand.Name
                    : ProductBrand.Name + " (Beta " + AppVersion.Substring(betaMarker + 6) + ")");
                key.SetValue("DisplayVersion", AppVersion);
                key.SetValue("Publisher", ProductBrand.Name);
                key.SetValue("InstallLocation", installDir);
                key.SetValue("DisplayIcon", Path.Combine(installDir, ExeName));
                key.SetValue("UninstallString", "\"" + Path.Combine(installDir, "Uninstall.bat") + "\"");
            }
        }
        catch
        {
        }
    }

    private static bool HasInstallationFiles(string path)
    {
        try
        {
            if (File.Exists(Path.Combine(path, ExeName)) ||
                File.Exists(Path.Combine(path, "WindowsAppProtector.WinUI.dll")) ||
                File.Exists(Path.Combine(path, ServiceExeName)) ||
                File.Exists(Path.Combine(path, "WindowsAppProtector.exe")) ||
                File.Exists(Path.Combine(path, "WindowsAppProtector-1.6.0.exe")) ||
                File.Exists(Path.Combine(path, "Uninstall.bat")))
            {
                return true;
            }

            foreach (string entry in Directory.GetFileSystemEntries(path))
            {
                string name = Path.GetFileName(entry);
                if (name.StartsWith("WindowsAppProtector", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(AppName, StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Uninstall.bat", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return !Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch
        {
            string folderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            return folderName.StartsWith(AppName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IEnumerable<string> FindInstallDirectoriesUnder(string programFilesDir)
    {
        if (string.IsNullOrEmpty(programFilesDir) || !Directory.Exists(programFilesDir))
        {
            return Enumerable.Empty<string>();
        }

        return Directory.GetDirectories(programFilesDir, AppName + "*")
            .Where(path =>
                string.Equals(Path.GetFileName(path), AppName, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).StartsWith(AppName + " ", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).StartsWith(AppName + ".old.", StringComparison.OrdinalIgnoreCase))
            .Where(HasInstallationFiles);
    }

    private static List<string> FindPreviousInstallDirectories(string programFilesDir, string installDir)
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using (var localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var key = localMachine.OpenSubKey(UninstallRegistryPath))
            {
                string registeredDir = key == null ? null : Convert.ToString(key.GetValue("InstallLocation"));
                if (!string.IsNullOrWhiteSpace(registeredDir) && Directory.Exists(registeredDir))
                {
                    try
                    {
                        ValidateInstallDirectoryRemoval(registeredDir);
                        directories.Add(Path.GetFullPath(registeredDir).TrimEnd(Path.DirectorySeparatorChar));
                    }
                    catch
                    {
                    }
                }
            }
        }

        foreach (string root in new[] { programFilesDir, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            foreach (string directory in FindInstallDirectoriesUnder(root))
            {
                try
                {
                    ValidateInstallDirectoryRemoval(directory);
                    directories.Add(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar));
                }
                catch
                {
                }
            }
        }

        if (Directory.Exists(installDir))
        {
            directories.Add(Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar));
        }

        return directories.OrderByDescending(path => path.Length).ToList();
    }

    private static void ValidateInstallDirectoryRemoval(string path)
    {
        string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var protectedRoots = new[]
        {
            Path.GetPathRoot(fullPath),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        };
        if (protectedRoots.Any(root => !string.IsNullOrEmpty(root) &&
                string.Equals(fullPath, root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) ||
            !HasInstallationFiles(fullPath))
        {
            throw new IOException(UiLanguage.T("기존 WAP 설치 폴더임을 확인할 수 없어 제거하지 않았습니다: ", "Not removed, because this could not be confirmed as an existing WAP install folder: ") + fullPath);
        }

        string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
        if (self.StartsWith(fullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(UiLanguage.T("설치 파일을 기존 설치 폴더 밖으로 복사한 뒤 실행하세요.", "Copy the installer outside the existing install folder, then run it again."));
        }

        for (var directory = new DirectoryInfo(fullPath); directory != null; directory = directory.Parent)
        {
            try
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new LinkedFolderException(UiLanguage.T("연결된 설치 폴더는 자동 제거할 수 없습니다: ", "A linked install folder cannot be removed automatically: ") + fullPath);
                }
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
            }
        }

        var pending = new Queue<string>();
        pending.Enqueue(fullPath);
        while (pending.Count > 0)
        {
            string current = pending.Dequeue();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(current);
            }
            catch
            {
                continue;
            }

            foreach (string entry in entries)
            {
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new LinkedFolderException(UiLanguage.T("설치 폴더 안에 연결된 항목이 있어 제거하지 않았습니다: ", "Not removed, because the install folder contains a linked item: ") + entry);
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Enqueue(entry);
                    }
                }
                catch (LinkedFolderException)
                {
                    throw;
                }
                catch (IOException)
                {
                }
                catch
                {
                    // Locked or delete-pending files are ignored during reparse point check
                }
            }
        }
    }

    // Marks the "linked folder" refusals so callers do not have to match on the (localized) message text.
    private sealed class LinkedFolderException : IOException
    {
        internal LinkedFolderException(string message) : base(message) { }
    }

    private static void RemovePreviousInstallRegistration()
    {
        RunHidden("schtasks.exe", "/Delete /TN \"Windows App Protector\" /F");
        using (var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
        {
            if (runKey != null) runKey.DeleteValue(AppName, false);
        }
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        string startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
        foreach (string name in new[] { AppName, ProductBrand.Name })
        {
            File.Delete(Path.Combine(desktop, name + ".lnk"));
            File.Delete(Path.Combine(startMenu, name + ".lnk"));
            File.Delete(Path.Combine(startMenu, name + " Uninstall.lnk"));
        }
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using (var localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            {
                localMachine.DeleteSubKeyTree(UninstallRegistryPath, false);
            }
        }
    }

    private static void ForceClearFilePermissions(string path)
    {
        try
        {
            RunHidden("takeown.exe", "/F \"" + path + "\" /A");
            RunHidden("icacls.exe", "\"" + path + "\" /grant *S-1-5-32-544:F /C /Q");
        }
        catch
        {
        }
    }

    private static void CopyPayloadDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            string destFile = Path.Combine(destination, Path.GetFileName(file));
            CopyFileWithRetry(file, destFile);
        }
        foreach (string directory in Directory.GetDirectories(source))
        {
            CopyPayloadDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private static void CopyFileWithRetry(string sourceFile, string destFile)
    {
        if (File.Exists(destFile))
        {
            try
            {
                File.SetAttributes(destFile, FileAttributes.Normal);
            }
            catch
            {
                ForceClearFilePermissions(destFile);
                try { File.SetAttributes(destFile, FileAttributes.Normal); } catch { }
            }
        }

        try
        {
            File.Copy(sourceFile, destFile, true);
            return;
        }
        catch
        {
            ForceClearFilePermissions(destFile);
            try
            {
                File.Copy(sourceFile, destFile, true);
                return;
            }
            catch
            {
                try
                {
                    string tempPath = destFile + "." + Guid.NewGuid().ToString("N") + ".deleteme";
                    File.Move(destFile, tempPath);
                    try { File.Delete(tempPath); } catch { }
                }
                catch
                {
                }

                File.Copy(sourceFile, destFile, true);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return;
        }

        try
        {
            CleanDirectoryContents(path);
            Directory.Delete(path, true);
        }
        catch
        {
        }
    }

    private static void CleanDirectoryContents(string dirPath)
    {
        if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath))
        {
            return;
        }

        try
        {
            ForceClearFilePermissions(dirPath);
        }
        catch
        {
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories);
        }
        catch
        {
            files = Array.Empty<string>();
        }

        foreach (string file in files)
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch
            {
                ForceClearFilePermissions(file);
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }

            try
            {
                File.Delete(file);
            }
            catch
            {
                try
                {
                    ForceClearFilePermissions(file);
                    File.Delete(file);
                }
                catch
                {
                    try
                    {
                        string tempPath = file + "." + Guid.NewGuid().ToString("N") + ".deleteme";
                        File.Move(file, tempPath);
                        try { File.Delete(tempPath); } catch { }
                    }
                    catch
                    {
                        try
                        {
                            MoveFileExW(file, null, MoveFileDelayUntilReboot);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(dirPath, "*", SearchOption.AllDirectories)
                .OrderByDescending(d => d.Length)
                .ToArray();
        }
        catch
        {
            subDirs = Array.Empty<string>();
        }

        foreach (string subDir in subDirs)
        {
            try
            {
                Directory.Delete(subDir, false);
            }
            catch
            {
            }
        }
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        CleanDirectoryContents(path);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return;
                }

                Directory.Delete(path, true);
                return;
            }
            catch
            {
                StopAndDeleteService();
                CleanupOldProcesses();
                Thread.Sleep(300);
            }
        }

        try
        {
            MoveFileExW(path, null, MoveFileDelayUntilReboot);
        }
        catch
        {
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);
    private const uint MoveFileDelayUntilReboot = 0x00000004;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
