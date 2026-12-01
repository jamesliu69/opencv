using System.Globalization;
using VisionPro.Security;

namespace VisionPro
{
    internal static class Program
    {
        /// <summary>啟動 WinForms 應用程式或依命令列執行離線驗證。</summary>
        [STAThread]
        private static int Main(string[] args)
        {
            ApplicationConfiguration.Initialize();

            if(args.Length is >= 2 and <= 4 && args[0] == "--self-test")
            {
                AppLog.Initialize(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "test-logs"));
                int status;

                try
                {
                    status = Verification.Run(args[1], args.Length >= 3 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 100, args.Length == 4 ? args[3] : null);
                }
                finally
                {
                    AppLog.Close();
                }
                return CheckLogResult(args[1], status);
            }

            if(args.Length == 2 && args[0] == "--ui-test")
            {
                return MainForm.VerifyUi(args[1]);
            }

            if(args.Length == 5 && args[0] == "--ocr-self-test")
            {
                AppLog.Initialize(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "ocr-test-logs"));
                int status;

                try
                {
                    status = Verification.RunOcr(args[1], args[2], args[3], args[4]);
                }
                finally
                {
                    AppLog.Close();
                }
                return CheckLogResult(args[1], status);
            }

            if(args.Length == 3 && args[0] == "--soak-test")
            {
                AppLog.Initialize(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "soak-logs"));
                int status;

                try
                {
                    status = SoakVerification.Run(args[1], TimeSpan.FromSeconds(int.Parse(args[2], CultureInfo.InvariantCulture)));
                }
                finally
                {
                    AppLog.Close();
                }
                return CheckLogResult(args[1], status);
            }

            if(args.Length == 3 && args[0] == "--scale-test")
            {
                if(!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int rows) || rows < 1)
                {
                    Console.Error.WriteLine("--scale-test rows 必須是正整數。");
                    return 2;
                }
                AppLog.Initialize(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "scale-logs"));
                int status;

                try
                {
                    status = HistoryScaleVerification.Run(args[1], rows);
                }
                finally
                {
                    AppLog.Close();
                }
                return CheckLogResult(args[1], status);
            }

            if(args.Length == 2 && args[0] == "--machine-fingerprint")
            {
                File.WriteAllText(args[1], LicensePolicy.MachineFingerprint());
                return 0;
            }
            string      root               = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VisionPro");
            FileStream? applicationLease   = null;
            bool        loggingInitialized = false;

            try
            {
                // Exclusive application ownership of the active data root prevents another
                // instance from running production or maintenance concurrently.
                applicationLease = AcquireApplicationLease(root);
                AppLog.Initialize(root);
                loggingInitialized = true;
                AppLog.For("Application", "Program", "APP_START").Information("VisionPro 啟動，版本 {Version}", typeof(Program).Assembly.GetName().Version);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                var license  = LicensePolicy.Open(root);
                var security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
                security.InitializeDefaultAdministrator();
                var       session = security.StartUserSession();
                using var form    = new MainForm(root, security, session, license);
                Application.Run(form);
                return 0;
            }
            catch(Exception ex)
            {
                if(loggingInitialized)
                {
                    AppLog.For("Alarm", "Program", "APP_FATAL").Fatal(ex, "應用程式啟動或執行失敗");
                }
                MessageBox.Show(ex.Message, "VisionPro 啟動失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            finally
            {
                try
                {
                    if(loggingInitialized)
                    {
                        try
                        {
                            AppLog.For("Application", "Program", "APP_STOP").Information("VisionPro 關閉");
                        }
                        finally
                        {
                            AppLog.Close();
                        }
                    }
                }
                finally
                {
                    applicationLease?.Dispose();
                }
            }
        }

        internal static FileStream AcquireApplicationLease(string root)
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var chain = new Stack<string>();

            for(DirectoryInfo? directory = new(root); directory is not null; directory = directory.Parent)
                chain.Push(directory.FullName);

            foreach(string path in chain)
            {
                if(!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }

                if((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != FileAttributes.Directory)
                {
                    throw new InvalidDataException("應用程式資料根不得包含重新解析點或裝置：" + path);
                }
            }
            string lockPath = Path.Combine(root, "Application.lock");
            CheckLockPath();
            var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            try
            {
                CheckLockPath();
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }

            void CheckLockPath()
            {
                try
                {
                    if((File.GetAttributes(lockPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    {
                        throw new InvalidDataException("Application.lock 必須是一般檔案。");
                    }
                }
                catch(FileNotFoundException)
                {
                }
            }
        }

        private static int CheckLogResult(string reportPath, int status)
        {
            if(AppLog.WriteFailures == 0)
            {
                return status;
            }
            File.AppendAllText(reportPath, $"FAIL 診斷 Log 寫入/Flush 失敗次數：{AppLog.WriteFailures}{Environment.NewLine}");
            return 1;
        }
    }
}
