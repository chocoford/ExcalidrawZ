using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ExcalidrawZ.Packaging
{
    internal sealed partial class GitHubSetup : Window
    {
        private const string AppName = "ExcalidrawZ";
        private const int UseImmersiveDarkMode = 20;
        private static readonly CultureInfo UiCulture = CultureInfo.CurrentUICulture;
        private static readonly string Caption = Local("ExcalidrawZ Setup", "ExcalidrawZ 安装程序", "ExcalidrawZ 安裝程式");

        private readonly bool alreadyInstalled;
        private readonly TextBlock heading;
        private readonly TextBlock packageDetails;
        private readonly TextBox location;
        private readonly Button browse;
        private readonly Button useDefault;
        private readonly FrameworkElement installationStatus;
        private readonly ProgressBar progress;
        private readonly RotateTransform progressActivityRotation;
        private readonly TextBlock progressText;
        private readonly TextBlock progressPercent;
        private readonly TextBlock progressTiming;
        private readonly Border errorBox;
        private readonly TextBlock errorText;
        private readonly Button install;
        private readonly Button cancel;
        private readonly FrameworkElement heroContent;
        private readonly FrameworkElement locationSection;
        private readonly FrameworkElement locationHeading;
        private readonly FrameworkElement locationField;
        private readonly FrameworkElement finishOptions;
        private readonly CheckBox openApp;
        private readonly CheckBox desktopShortcut;
        private readonly FrameworkElement actions;
        private bool installing;
        private InstallationResult installation;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int byteCount);

        [STAThread]
        private static int Main(string[] args)
        {
            bool silent = args.Contains("--silent") || args.Contains("-s");
            try
            {
                string requestedLocation = null;
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--silent" || args[i] == "-s") continue;
                    if ((args[i] == "--installto" || args[i] == "-t") && i + 1 < args.Length)
                        requestedLocation = args[++i];
                    else
                        throw new ArgumentException("Usage: Setup.exe [--silent] [--installto <directory>]");
                }

                string existing = FindExistingInstallation();
                string destination = existing ?? requestedLocation ?? DefaultLocation;
                if (silent)
                {
                    return RunInstaller(requestedLocation ?? destination).RequiresRestart ? RestartRequiredExitCode : 0;
                }

                return new Application().Run(new GitHubSetup(destination, existing != null));
            }
            catch (Exception error)
            {
                if (!silent) MessageBox.Show(error.Message, Caption, MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        private GitHubSetup(string initialLocation, bool alreadyInstalled)
        {
            this.alreadyInstalled = alreadyInstalled;
            Title = Caption;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            UseLayoutRounding = true;
            Width = 664;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var assembly = Assembly.GetExecutingAssembly();
            Grid layout;
            using (Stream resource = assembly.GetManifestResourceStream("SetupLayout"))
                layout = (Grid)XamlReader.Load(resource);
            bool dark = !SystemParameters.HighContrast && Equals(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0);
            ApplyTheme(layout.Resources, dark, SystemParameters.HighContrast);
            Background = (Brush)layout.Resources["Surface"];
            Content = layout;

            var mark = (Image)layout.FindName("AppIcon");
            using (Stream resource = assembly.GetManifestResourceStream("AppMark"))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = resource;
                image.EndInit();
                mark.Source = Icon = image;
            }
            heading = (TextBlock)layout.FindName("Heading");
            heroContent = (FrameworkElement)layout.FindName("HeroContent");
            locationSection = (FrameworkElement)layout.FindName("LocationSection");
            locationHeading = (FrameworkElement)layout.FindName("LocationHeading");
            locationField = (FrameworkElement)layout.FindName("LocationField");
            finishOptions = (FrameworkElement)layout.FindName("FinishOptions");
            openApp = (CheckBox)layout.FindName("OpenApp");
            openApp.Content = Local("Launch ExcalidrawZ", "启动 ExcalidrawZ", "啟動 ExcalidrawZ");
            desktopShortcut = (CheckBox)layout.FindName("DesktopShortcut");
            desktopShortcut.Content = Local("Create a desktop shortcut", "创建桌面快捷方式", "建立桌面捷徑");
            actions = (FrameworkElement)layout.FindName("Actions");
            heading.Text = Local("Install ExcalidrawZ", "安装 ExcalidrawZ", "安裝 ExcalidrawZ");
            packageDetails = (TextBlock)layout.FindName("PackageDetails");
            string scope = Local("For all users on this PC", "为此电脑上的所有用户安装", "為此電腦上的所有使用者安裝");
            using (var reader = new StreamReader(assembly.GetManifestResourceStream("SetupVersion")))
                packageDetails.Text = Local("Version ", "版本 ", "版本 ") + reader.ReadToEnd().Trim() + "  ·  " + scope;

            var label = (TextBlock)layout.FindName("LocationLabel");
            label.Text = alreadyInstalled ? Local("Current installation location", "当前安装位置", "目前的安裝位置")
                : Local("Installation location", "安装位置", "安裝位置");
            location = (TextBox)layout.FindName("Location");
            location.Text = initialLocation;
            location.IsReadOnly = alreadyInstalled;
            browse = (Button)layout.FindName("Browse");
            browse.Content = Local("Browse…", "浏览…", "瀏覽…");
            browse.IsEnabled = !alreadyInstalled;
            useDefault = (Button)layout.FindName("UseDefault");
            useDefault.Content = Local("Use default location", "恢复默认位置", "還原預設位置");
            installationStatus = (FrameworkElement)layout.FindName("InstallationStatus");
            progress = (ProgressBar)layout.FindName("Progress");
            progressActivityRotation = (RotateTransform)layout.FindName("ProgressActivityRotation");
            ((TextBlock)layout.FindName("ProgressTitle")).Text = Local("Installation progress", "安装进度", "安裝進度");
            progressText = (TextBlock)layout.FindName("ProgressText");
            progressPercent = (TextBlock)layout.FindName("ProgressPercent");
            progressPercent.Text = 0.ToString("P0", UiCulture);
            progress.ValueChanged += (sender, args) => progressPercent.Text = (Math.Floor(args.NewValue) / 100).ToString("P0", UiCulture);
            progressTiming = (TextBlock)layout.FindName("ProgressTiming");
            errorBox = (Border)layout.FindName("ErrorBox");
            errorText = (TextBlock)layout.FindName("ErrorText");
            install = (Button)layout.FindName("Install");
            install.Content = Local("Install", "安装", "安裝");
            cancel = (Button)layout.FindName("Cancel");
            cancel.Content = Local("Cancel", "取消", "取消");

            UpdateDefaultAction();
            browse.Click += (sender, args) => Browse();
            useDefault.Click += (sender, args) => location.Text = DefaultLocation;
            location.TextChanged += (sender, args) =>
            {
                UpdateDefaultAction();
                errorBox.Visibility = Visibility.Collapsed;
            };
            install.Click += async (sender, args) =>
            {
                if (installation == null) await InstallAsync();
                else if (installation.RequiresRestart) Close();
                else await FinishAsync();
            };
            cancel.Click += (sender, args) => Close();
            Loaded += (sender, args) =>
            {
                Reveal(heroContent, 14, 420);
                Reveal(locationSection, 12, 390, 65);
                Reveal(actions, 8, 350, 115);
                if (!SystemParameters.ClientAreaAnimation) return;
                var scale = new ScaleTransform(0.9, 0.9);
                mark.RenderTransformOrigin = new Point(0.5, 0.5);
                mark.RenderTransform = scale;
                var grow = new DoubleAnimation(0.9, 1, TimeSpan.FromMilliseconds(560));
                grow.EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape || installing) return;
                args.Handled = true;
                Close();
            };
            Closing += (sender, args) => args.Cancel = installing;
            if (dark) SourceInitialized += (sender, args) =>
            {
                int enabled = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
            };
        }

        private static void ApplyTheme(ResourceDictionary resources, bool dark, bool highContrast)
        {
            if (highContrast)
            {
                foreach (string key in new[] { "Surface", "FooterSurface", "ErrorSurface" }) resources[key] = SystemColors.WindowBrush;
                resources["HeroStart"] = resources["HeroEnd"] = SystemColors.WindowColor;
                foreach (string key in new[] { "Ink", "Muted", "Line", "FieldLine", "ErrorInk", "ErrorLine" }) resources[key] = SystemColors.WindowTextBrush;
                resources["Hover"] = resources["Pressed"] = SystemColors.ControlBrush;
                resources["Accent"] = resources["AccentHover"] = SystemColors.HighlightBrush;
                resources["AccentInk"] = SystemColors.HighlightTextBrush;
            }
            else if (dark)
            {
                foreach (string pair in new[] {
                    "Surface:#232329", "HeroStart:#302643", "HeroEnd:#242E45", "FooterSurface:#25252D", "Ink:#F2F1F6",
                    "Muted:#C4C2D1", "Line:#3B3A48", "FieldLine:#686678", "Hover:#32313D", "Pressed:#3A3849",
                    "Accent:#B4A5FE", "AccentInk:#23174B", "AccentHover:#C5B9FF", "ErrorInk:#FFC2C9",
                    "ErrorSurface:#38262E", "ErrorLine:#745662",
                })
                {
                    string[] entry = pair.Split(':');
                    var color = (Color)ColorConverter.ConvertFromString(entry[1]);
                    resources[entry[0]] = resources[entry[0]] is Color ? (object)color : new SolidColorBrush(color);
                }
            }
        }

        private static void Reveal(UIElement element, double distance, int milliseconds, int delay = 0)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var shift = new TranslateTransform(0, distance);
            element.RenderTransform = shift;
            element.Opacity = 0;
            var duration = TimeSpan.FromMilliseconds(milliseconds);
            var begin = TimeSpan.FromMilliseconds(delay);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            shift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(distance, 0, duration) { BeginTime = begin, EasingFunction = ease });
            element.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, duration) { BeginTime = begin, EasingFunction = ease });
        }

        private void UpdateDefaultAction()
        {
            useDefault.Visibility = !alreadyInstalled && installation == null && !SamePath(location.Text.Trim(), DefaultLocation)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowError(string message)
        {
            errorText.Text = message;
            errorBox.Visibility = Visibility.Visible;
            Reveal(errorBox, 6, 210);
        }

        private void Browse()
        {
            try
            {
                string initialFolder = ProgramFiles;
                try
                {
                    string parent = Path.GetDirectoryName(location.Text.Trim());
                    if (Directory.Exists(parent)) initialFolder = parent;
                }
                catch (ArgumentException) { }
                catch (PathTooLongException) { }

                string folder = SetupFolderPicker.Pick(new WindowInteropHelper(this).Handle, initialFolder,
                    Local("Choose where to install ExcalidrawZ", "选择 ExcalidrawZ 的安装位置", "選擇 ExcalidrawZ 的安裝位置"));
                if (folder != null)
                    location.Text = SamePath(Path.GetFileName(folder), AppName) ? folder : Path.Combine(folder, AppName);
            }
            catch (COMException error) { ShowError(error.Message); }
        }

        private async Task InstallAsync()
        {
            string requestedLocation = location.Text;
            installing = true;
            locationHeading.Visibility = locationField.Visibility = Visibility.Collapsed;
            installationStatus.Visibility = Visibility.Visible;
            errorBox.Visibility = Visibility.Collapsed;
            location.IsEnabled = browse.IsEnabled = useDefault.IsEnabled = install.IsEnabled = cancel.IsEnabled = false;
            Reveal(installationStatus, 6, 240);
            try
            {
                installation = await InstallWithProgressAsync(requestedLocation);
                if (installation.RequiresRestart)
                {
                    heading.Text = Local("Restart required", "需要重新启动", "需要重新啟動");
                    packageDetails.Text = Local("Restart Windows to finish installing ExcalidrawZ.",
                        "重新启动 Windows 以完成 ExcalidrawZ 安装。", "重新啟動 Windows 以完成 ExcalidrawZ 安裝。");
                }
                else
                {
                    heading.Text = Local("Installation complete", "安装完成", "安裝完成");
                    packageDetails.Text = Local("Open ExcalidrawZ from the Start menu.",
                        "可以从「开始」菜单打开 ExcalidrawZ。", "可以從「開始」功能表開啟 ExcalidrawZ。");
                    finishOptions.Visibility = Visibility.Visible;
                    Reveal(finishOptions, 8, 300, 35);
                }
                install.Content = Local("Finish", "完成", "完成");
                cancel.Visibility = Visibility.Collapsed;
                Reveal(heroContent, 8, 330);
                Reveal(actions, 6, 280, 55);
            }
            catch (Exception error) { ShowError(error.Message); }
            finally
            {
                installing = false;
                installationStatus.Visibility = Visibility.Collapsed;
                if (installation == null)
                    locationHeading.Visibility = locationField.Visibility = Visibility.Visible;
                location.IsEnabled = useDefault.IsEnabled = cancel.IsEnabled = true;
                browse.IsEnabled = !alreadyInstalled && installation == null;
                install.IsEnabled = true;
                install.Focus();
            }
        }

        private async Task FinishAsync()
        {
            installing = true;
            install.IsEnabled = finishOptions.IsEnabled = false;
            errorBox.Visibility = Visibility.Collapsed;
            try
            {
                await CompleteInExplorerAsync();
            }
            catch (Exception error)
            {
                ShowError(error.Message);
                return;
            }
            finally
            {
                installing = false;
                install.IsEnabled = finishOptions.IsEnabled = true;
            }
            Close();
        }

        private static string Local(string english, string simplified, string traditional)
        {
            if (UiCulture.TwoLetterISOLanguageName != "zh") return english;
            return UiCulture.Name == "zh-Hant" || UiCulture.Parent.Name == "zh-Hant" ? traditional : simplified;
        }
    }
}
