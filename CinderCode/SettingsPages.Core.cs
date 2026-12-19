using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AgentCode.Llm;
using Microsoft.Win32;

namespace AgentCode;

public partial class SettingsWindow
{
    static readonly string[] AvatarPalette = { "#B14F80", "#D97757", "#4A7FB8", "#5A9A6E", "#8B6BB1", "#C48A3B" };

    // =========================================================================
    // 1. GENERAL
    // =========================================================================
    FrameworkElement BuildGeneralPage()
    {
        var sp = _ui.CreatePage("general", "General", "Profile, startup behavior, workspace defaults, and settings backup.", () =>
        {
            _work.StartupBehavior = StartupBehavior.RestoreLastWorkspace;
            _work.LaunchAtStartup = false;
            _work.DefaultFolder = "";
            _work.DefaultProjectDir = "";
            _work.Language = "en-US";
            _work.AutoCheckUpdates = true;
            _work.UpdateChannel = "Stable";
            _work.ConfirmExitWithActiveTasks = true;
            _work.RestoreWorkspaceOnStartup = true;
            _work.AutoSaveSettings = true;
            _work.SendOnEnter = true;
            RebuildAllPages();
            SelectSection("general");
            MarkDirty();
        });

        // Profile card
        var avatarHost = new Grid { Width = 56, Height = 56, Margin = new Thickness(0, 0, 0, 8) };
        var colorsPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var removeBtn = new Button { Content = "Remove picture", Padding = new Thickness(12, 5, 12, 5), FontSize = 12.5 };

        void RefreshAvatar()
        {
            avatarHost.Children.Clear();
            avatarHost.Children.Add(Theme.BuildAvatar(_work, 56, 22));
            bool hasPic = !string.IsNullOrWhiteSpace(_work.ProfileAvatarPath) && File.Exists(_work.ProfileAvatarPath);
            removeBtn.Visibility = hasPic ? Visibility.Visible : Visibility.Collapsed;
            colorsPanel.Children.Clear();
            foreach (var hex in AvatarPalette)
            {
                bool sel = string.Equals(_work.ProfileColor, hex, StringComparison.OrdinalIgnoreCase);
                var dot = new Ellipse
                {
                    Width = 14, Height = 14, Fill = Theme.B(hex),
                    Stroke = sel ? Brushes.White : Theme.Border, StrokeThickness = sel ? 1.8 : 1,
                    Margin = new Thickness(2, 0, 2, 0), Cursor = System.Windows.Input.Cursors.Hand
                };
                var c = hex;
                dot.MouseLeftButtonUp += (_, _) => { _work.ProfileColor = c; RefreshAvatar(); MarkDirty(); };
                colorsPanel.Children.Add(dot);
            }
        }
        RefreshAvatar();

        var nameBox = new TextBox { Text = _work.ProfileName ?? "", Margin = new Thickness(0, 0, 0, 10) };
        nameBox.TextChanged += (_, _) => { _work.ProfileName = nameBox.Text.Trim(); RefreshAvatar(); MarkDirty(); };

        var chooseBtn = new Button { Content = "Choose picture…", Padding = new Thickness(12, 5, 12, 5), FontSize = 12.5, Margin = new Thickness(0, 0, 8, 0) };
        chooseBtn.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Choose profile picture", Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (dlg.ShowDialog(this) == true)
            {
                try { _work.ProfileAvatarPath = Storage.SaveAvatarImage(dlg.FileName); RefreshAvatar(); MarkDirty(); }
                catch (Exception ex) { ShowToast("Could not load image: " + ex.Message, true); }
            }
        };
        removeBtn.Click += (_, _) => { _work.ProfileAvatarPath = ""; RefreshAvatar(); MarkDirty(); };

        var profGrid = new Grid();
        profGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        profGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftCol.Children.Add(avatarHost);
        leftCol.Children.Add(colorsPanel);
        var rightCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rightCol.Children.Add(new TextBlock { Text = "Display name", Foreground = Theme.Muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
        rightCol.Children.Add(nameBox);
        var pBtns = new StackPanel { Orientation = Orientation.Horizontal };
        pBtns.Children.Add(chooseBtn);
        pBtns.Children.Add(removeBtn);
        rightCol.Children.Add(pBtns);
        Grid.SetColumn(rightCol, 2);
        profGrid.Children.Add(leftCol);
        profGrid.Children.Add(rightCol);
        sp.Children.Add(_ui.Group("Profile", "Customize your display name and avatar shown in the sidebar and account menu.", profGrid));

        // Startup & Workspace
        sp.Children.Add(_ui.Group("Startup & Workspace", null,
            _ui.DropdownRow("general", "General", "Application startup behavior", "What Cinder Code opens when launched.",
                new[] { "RestoreLastWorkspace", "OpenDefaultWorkspace", "Empty" }, _work.StartupBehavior.ToString(),
                v => { if (Enum.TryParse<StartupBehavior>(v, out var sb)) _work.StartupBehavior = sb; }),
            _ui.ToggleRow("general", "General", "Restore previous workspace on startup", "Reopen your most recent folder and session automatically.",
                _work.RestoreWorkspaceOnStartup, v => _work.RestoreWorkspaceOnStartup = v),
            _ui.ToggleRow("general", "General", "Launch at Windows startup", "Registers Cinder Code in HKCU Run so it launches when you sign in.",
                _work.LaunchAtStartup, v => _work.LaunchAtStartup = v),
            _ui.PathRow("general", "General", "Default workspace directory", "Initial working folder for new sessions.",
                _work.DefaultFolder, v => _work.DefaultFolder = v),
            _ui.PathRow("general", "General", "Default project directory", "Base folder suggested when browsing for projects.",
                _work.DefaultProjectDir, v => _work.DefaultProjectDir = v)
        ));

        // Behavior & Updates
        var checkUpdatesBtn = new Button { Content = "Check for updates", Padding = new Thickness(12, 5, 12, 5), FontSize = 12 };
        var updateNote = new TextBlock { Text = "Current version: 1.0.0", Foreground = Theme.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        checkUpdatesBtn.Click += async (_, _) =>
        {
            updateNote.Text = "Checking…";
            try
            {
                await Task.Delay(250);
                if (_isClosed) return;
                updateNote.Text = $"Up to date (v1.0.0 · {_work.UpdateChannel} channel; no remote update server configured).";
            }
            catch { }
        };
        var updRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        updRow.Children.Add(checkUpdatesBtn);
        updRow.Children.Add(updateNote);

        sp.Children.Add(_ui.Group("Behavior & Updates", null,
            _ui.DropdownRow("general", "General", "Default language", "Preferred language hint for assistant replies.",
                new[] { "en-US", "es-ES", "fr-FR", "de-DE", "ja-JP", "zh-CN", "pt-BR" }, _work.Language, v => _work.Language = v),
            _ui.ToggleRow("general", "General", "Press Enter to send", "When off, use Ctrl+Enter to send and Enter for newlines.",
                _work.SendOnEnter, v => _work.SendOnEnter = v),
            _ui.ToggleRow("general", "General", "Confirm before exiting with active tasks", "Prompt before closing while an agent run is active.",
                _work.ConfirmExitWithActiveTasks, v => _work.ConfirmExitWithActiveTasks = v),
            _ui.ToggleRow("general", "General", "Automatically save settings", "Apply and persist changes as you edit without waiting for Save.",
                _work.AutoSaveSettings, v => _work.AutoSaveSettings = v),
            _ui.ToggleRow("general", "General", "Automatic update checking", "Check update preference on startup.",
                _work.AutoCheckUpdates, v => _work.AutoCheckUpdates = v),
            _ui.DropdownRow("general", "General", "Update channel", "Release track preference.",
                new[] { "Stable", "Beta" }, _work.UpdateChannel, v => _work.UpdateChannel = v),
            updRow
        ));

        return sp;
    }

    // =========================================================================
    // 2. PROVIDERS & API KEYS
    // =========================================================================
    void BuildProvidersPage(string preselectProvider)
    {
        ProvidersTabHost.Children.Clear();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var items = new ObservableCollection<ProviderProfile>(_work.Providers);
        var list = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        list.ItemsSource = items;

        var addBtn = new Button { Content = "＋ Add custom provider", Margin = new Thickness(0, 0, 0, 6) };
        var dupBtn = new Button { Content = "Duplicate profile", Margin = new Thickness(0, 0, 0, 6), FontSize = 12.5 };
        var removeBtn = new Button { Content = "Remove selected" };

        var leftDock = new DockPanel();
        var topHdr = new TextBlock { Text = "AI PROVIDERS & PROFILES", Foreground = Theme.Muted, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 8) };
        DockPanel.SetDock(topHdr, Dock.Top);
        var botBtns = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        botBtns.Children.Add(addBtn);
        botBtns.Children.Add(dupBtn);
        botBtns.Children.Add(removeBtn);
        DockPanel.SetDock(botBtns, Dock.Bottom);
        leftDock.Children.Add(topHdr);
        leftDock.Children.Add(botBtns);
        leftDock.Children.Add(list);
        grid.Children.Add(leftDock);

        // Right scrollable details
        var rightStack = new StackPanel();
        var rightScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 2, 10, 0), Content = rightStack };
        Grid.SetColumn(rightScroll, 2);
        grid.Children.Add(rightScroll);

        var nameBox = new TextBox();
        var openAiRadio = new RadioButton { Content = "OpenAI-compatible", Margin = new Thickness(0, 0, 16, 0) };
        var anthropicRadio = new RadioButton { Content = "Anthropic Messages" };
        var urlBox = new TextBox();
        var modelBox = new TextBox();
        var manageModelsBtn = new Button { Content = "Add / manage models…", Margin = new Thickness(8, 0, 0, 0) };

        // API Key with Mask / Reveal toggle
        var keyPwd = new PasswordBox();
        var keyPlain = new TextBox { Visibility = Visibility.Collapsed };
        var revealBtn = new Button { Content = "Reveal", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5) };
        var needsKeyBox = new CheckBox { Content = "This provider requires an API key", Margin = new Thickness(0, 6, 0, 0) };
        var keyHint = new TextBlock { Foreground = Theme.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

        // Google OAuth card
        var googleStatus = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var gClientBox = new TextBox { FontSize = 12 };
        var gSecretBox = new PasswordBox { FontSize = 12 };
        var gProjBox = new TextBox { FontSize = 12 };
        var gSignBtn = new Button { Content = "Sign in with Google", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(12, 5, 12, 5), FontSize = 12.5, Margin = new Thickness(0, 0, 8, 0) };
        var gAdcBtn = new Button { Content = "Import gcloud ADC", Padding = new Thickness(10, 5, 10, 5), FontSize = 12, Margin = new Thickness(0, 0, 8, 0) };
        var gDiscBtn = new Button { Content = "Disconnect", Padding = new Thickness(10, 5, 10, 5), FontSize = 12 };
        var googleCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
        googleCard.SetResourceReference(Border.BackgroundProperty, "SideBg");
        googleCard.SetResourceReference(Border.BorderBrushProperty, "Border");

        var gHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(googleStatus, Dock.Right);
        gHead.Children.Add(googleStatus);
        gHead.Children.Add(new TextBlock { Text = "Google Account (OAuth 2.0)", FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        var gCredGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        gCredGrid.ColumnDefinitions.Add(new ColumnDefinition());
        gCredGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        gCredGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var gc1 = new StackPanel(); gc1.Children.Add(new TextBlock { Text = "OAuth Client ID", FontSize = 11.5, Foreground = Theme.Muted }); gc1.Children.Add(gClientBox);
        var gc2 = new StackPanel(); gc2.Children.Add(new TextBlock { Text = "Client Secret (optional)", FontSize = 11.5, Foreground = Theme.Muted }); gc2.Children.Add(gSecretBox);
        Grid.SetColumn(gc2, 2); gCredGrid.Children.Add(gc1); gCredGrid.Children.Add(gc2);
        var gBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        gBtns.Children.Add(gSignBtn); gBtns.Children.Add(gAdcBtn); gBtns.Children.Add(gDiscBtn);
        var gStack = new StackPanel();
        gStack.Children.Add(gHead);
        gStack.Children.Add(new TextBlock { Text = "Connect via Google Cloud OAuth Client ID or gcloud ADC (note: consumer Gemini web subscriptions don't grant API quota).", Foreground = Theme.Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        gStack.Children.Add(gCredGrid);
        gStack.Children.Add(new TextBlock { Text = "GCP Project ID (optional)", FontSize = 11.5, Foreground = Theme.Muted });
        gStack.Children.Add(gProjBox);
        gStack.Children.Add(gBtns);
        googleCard.Child = gStack;

        // Advanced provider options
        var headersBox = new TextBox { AcceptsReturn = true, Height = 64, FontFamily = Theme.Mono, FontSize = 12, ToolTip = "One per line: Header-Name: value" };
        var timeoutBox = new TextBox { Width = 90 };
        var retriesBox = new TextBox { Width = 90 };
        var concBox = new TextBox { Width = 90 };
        var streamBox = new CheckBox { Content = "Enable streaming responses (SSE)" };
        var fbProvBox = new ComboBox { Width = 180 };
        var fbModelBox = new TextBox { Width = 180 };

        var testBtn = new Button { Content = "Test connection", Margin = new Thickness(0, 0, 8, 0) };
        var clearKeyBtn = new Button { Content = "Clear key", Margin = new Thickness(0, 0, 10, 0) };
        var statusTxt = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };

        bool loading = false;
        ProviderProfile Sel() => list.SelectedItem as ProviderProfile;

        void RefreshGoogle(ProviderProfile p)
        {
            if (p.HasGoogleAuth)
            {
                googleStatus.Foreground = Theme.Green;
                googleStatus.Text = "Connected: " + (string.IsNullOrEmpty(p.GoogleEmail) ? "Google" : p.GoogleEmail);
                gDiscBtn.Visibility = Visibility.Visible;
            }
            else
            {
                googleStatus.Foreground = Theme.Muted;
                googleStatus.Text = "Not connected";
                gDiscBtn.Visibility = Visibility.Collapsed;
            }
        }

        void LoadSelected()
        {
            var p = Sel();
            if (p == null) return;
            loading = true;
            nameBox.Text = p.Name;
            openAiRadio.IsChecked = p.Kind == ProviderKind.OpenAiCompatible;
            anthropicRadio.IsChecked = p.Kind == ProviderKind.Anthropic;
            urlBox.Text = p.BaseUrl;
            modelBox.Text = p.Model;
            keyPwd.Password = p.ApiKey ?? "";
            keyPlain.Text = p.ApiKey ?? "";
            needsKeyBox.IsChecked = p.NeedsKey;
            keyHint.Text = p.Configured ? "Status: Configured ✓" : "Status: Key required";

            googleCard.Visibility = p.IsGoogle ? Visibility.Visible : Visibility.Collapsed;
            gClientBox.Text = p.GoogleClientId ?? "";
            gSecretBox.Password = p.GoogleClientSecret ?? "";
            gProjBox.Text = p.GoogleProjectId ?? "";
            RefreshGoogle(p);

            headersBox.Text = string.Join(Environment.NewLine, (p.CustomHeaders ?? new()).Select(kv => $"{kv.Key}: {kv.Value}"));
            timeoutBox.Text = p.TimeoutSeconds.ToString();
            retriesBox.Text = p.RetryAttempts.ToString();
            concBox.Text = p.MaxConcurrentRequests.ToString();
            streamBox.IsChecked = p.EnableStreaming;

            fbProvBox.Items.Clear();
            fbProvBox.Items.Add("(None)");
            foreach (var other in items) fbProvBox.Items.Add(other.Name);
            fbProvBox.SelectedItem = string.IsNullOrWhiteSpace(p.FallbackProvider) ? "(None)" : p.FallbackProvider;
            fbModelBox.Text = p.FallbackModel ?? "";
            statusTxt.Text = "";
            removeBtn.IsEnabled = items.Count > 1;
            loading = false;
        }

        void SaveField(object src)
        {
            if (loading) return;
            var p = Sel();
            if (p == null) return;
            p.BaseUrl = urlBox.Text.Trim();
            p.Model = modelBox.Text.Trim();
            p.Kind = anthropicRadio.IsChecked == true ? ProviderKind.Anthropic : ProviderKind.OpenAiCompatible;
            p.NeedsKey = needsKeyBox.IsChecked == true;
            p.ApiKey = (keyPlain.Visibility == Visibility.Visible ? keyPlain.Text : keyPwd.Password).Trim();
            if (src == keyPwd) keyPlain.Text = keyPwd.Password;
            if (src == keyPlain) keyPwd.Password = keyPlain.Text;

            p.GoogleClientId = gClientBox.Text.Trim();
            p.GoogleClientSecret = gSecretBox.Password.Trim();
            p.GoogleProjectId = gProjBox.Text.Trim();
            googleCard.Visibility = p.IsGoogle ? Visibility.Visible : Visibility.Collapsed;

            p.CustomHeaders = new();
            foreach (var line in headersBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = line.IndexOf(':');
                if (idx > 0) p.CustomHeaders[line[..idx].Trim()] = line[(idx + 1)..].Trim();
            }
            if (int.TryParse(timeoutBox.Text, out int t)) p.TimeoutSeconds = Math.Clamp(t, 10, 900);
            if (int.TryParse(retriesBox.Text, out int r)) p.RetryAttempts = Math.Clamp(r, 0, 5);
            if (int.TryParse(concBox.Text, out int c)) p.MaxConcurrentRequests = Math.Clamp(c, 1, 32);
            p.EnableStreaming = streamBox.IsChecked == true;
            p.FallbackProvider = fbProvBox.SelectedItem is string fp && fp != "(None)" ? fp : "";
            p.FallbackModel = fbModelBox.Text.Trim();

            if (src == keyPwd || src == keyPlain || src == urlBox || src == needsKeyBox)
                p.ModelsSyncedUtc = DateTime.MinValue;

            if (src == nameBox && nameBox.Text.Trim().Length > 0 && p.Name != nameBox.Text.Trim())
            {
                p.Name = nameBox.Text.Trim();
                int idx = items.IndexOf(p);
                if (idx >= 0 && idx < items.Count)
                {
                    loading = true;
                    items[idx] = p;
                    list.SelectedItem = p;
                    loading = false;
                }
            }
            _work.Providers = items.ToList();
            keyHint.Text = p.Configured ? "Status: Configured ✓" : "Status: Key required";
            MarkDirty();
        }

        void RemoveProvider(ProviderProfile p)
        {
            if (p == null) return;
            if (items.Count <= 1) { ShowToast("At least one provider is required.", true); return; }
            int i = items.IndexOf(p);
            bool wasSel = Sel() == p;
            items.Remove(p);
            _work.Providers = items.ToList();
            if (wasSel || Sel() == null) list.SelectedIndex = Math.Clamp(i, 0, items.Count - 1);
            if (_work.ActiveProvider == p.Name && Sel() != null) _work.ActiveProvider = Sel()!.Name;
            removeBtn.IsEnabled = items.Count > 1;
            MarkDirty();
        }

        // ListBox template with hover X delete button
        var dt = new DataTemplate(typeof(ProviderProfile));
        var dg = new FrameworkElementFactory(typeof(Grid));
        var c1 = new FrameworkElementFactory(typeof(ColumnDefinition)); c1.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var c2 = new FrameworkElementFactory(typeof(ColumnDefinition)); c2.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        dg.AppendChild(c1); dg.AppendChild(c2);
        var tbF = new FrameworkElementFactory(typeof(TextBlock));
        tbF.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        tbF.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        tbF.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var xF = new FrameworkElementFactory(typeof(Button));
        xF.SetValue(Button.ContentProperty, "✕");
        xF.SetValue(Button.FontSizeProperty, 10.0);
        xF.SetValue(FrameworkElement.WidthProperty, 22.0);
        xF.SetValue(FrameworkElement.HeightProperty, 22.0);
        xF.SetValue(Control.PaddingProperty, new Thickness(0));
        xF.SetValue(Control.BorderThicknessProperty, new Thickness(0));
        xF.SetValue(Grid.ColumnProperty, 1);
        xF.SetValue(FrameworkElement.ToolTipProperty, "Delete provider");
        xF.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
        {
            if (s is FrameworkElement fe && fe.DataContext is ProviderProfile p) { e.Handled = true; RemoveProvider(p); }
        }));
        dg.AppendChild(tbF); dg.AppendChild(xF);
        dt.VisualTree = dg;
        list.ItemTemplate = dt;

        list.SelectionChanged += (_, _) => LoadSelected();
        addBtn.Click += (_, _) =>
        {
            var p = new ProviderProfile { Name = "Custom " + (items.Count + 1), Kind = ProviderKind.OpenAiCompatible, BaseUrl = "https://", NeedsKey = true };
            items.Add(p); _work.Providers = items.ToList(); list.SelectedItem = p; MarkDirty();
        };
        dupBtn.Click += (_, _) =>
        {
            var cur = Sel();
            if (cur == null) return;
            var clone = cur.Clone();
            clone.Id = Guid.NewGuid().ToString("N")[..8];
            clone.Name = cur.Name + " (Profile)";
            items.Add(clone); _work.Providers = items.ToList(); list.SelectedItem = clone; MarkDirty();
        };
        removeBtn.Click += (_, _) => RemoveProvider(Sel());

        revealBtn.Click += (_, _) =>
        {
            bool showing = keyPlain.Visibility == Visibility.Visible;
            if (showing) { keyPwd.Password = keyPlain.Text; keyPlain.Visibility = Visibility.Collapsed; keyPwd.Visibility = Visibility.Visible; revealBtn.Content = "Reveal"; }
            else { keyPlain.Text = keyPwd.Password; keyPwd.Visibility = Visibility.Collapsed; keyPlain.Visibility = Visibility.Visible; revealBtn.Content = "Hide"; }
        };

        manageModelsBtn.Click += (_, _) =>
        {
            var p = Sel();
            if (p == null || _isClosed) return;
            var dlg = new AddModelWindow(_work, p.Name) { Owner = this };
            dlg.ShowDialog();
            if (_isClosed) return;
            if (dlg.Changed) { loading = true; modelBox.Text = p.Model; loading = false; MarkDirty(); }
        };

        gSignBtn.Click += async (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            gSignBtn.IsEnabled = false; statusTxt.Text = "Waiting for browser sign-in…";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await GoogleAuth.SignInAsync(p, gClientBox.Text, gSecretBox.Password, cts.Token);
                if (_isClosed) return;
                p.ModelsSyncedUtc = DateTime.MinValue; RefreshGoogle(p);
                statusTxt.Foreground = Theme.Green; statusTxt.Text = "Signed in as " + p.GoogleEmail;
                MarkDirty();
            }
            catch (Exception ex) { if (!_isClosed) { statusTxt.Foreground = Theme.Red; statusTxt.Text = ex.Message; } }
            finally { if (!_isClosed) gSignBtn.IsEnabled = true; }
        };
        gAdcBtn.Click += (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            if (GoogleAuth.TryImportGcloudAdc(p, out var msg))
            {
                loading = true; gClientBox.Text = p.GoogleClientId; gSecretBox.Password = p.GoogleClientSecret; gProjBox.Text = p.GoogleProjectId; loading = false;
                p.ModelsSyncedUtc = DateTime.MinValue; RefreshGoogle(p); statusTxt.Foreground = Theme.Green; MarkDirty();
            }
            else statusTxt.Foreground = Theme.Red;
            statusTxt.Text = msg;
        };
        gDiscBtn.Click += (_, _) => { var p = Sel(); if (p == null) return; GoogleAuth.Disconnect(p); RefreshGoogle(p); statusTxt.Text = "Disconnected Google OAuth."; MarkDirty(); };

        testBtn.Click += async (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            statusTxt.Foreground = Theme.Muted; statusTxt.Text = "Testing…";
            try
            {
                var client = Agent.CreateClient(p);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var r = await client.CompleteAsync("Reply with OK.", new List<ChatMsg> { new() { Role = "user", Text = "ping" } }, new List<ToolDef>(), cts.Token);
                int synced = 0; try { synced = await ModelLimits.SyncModelsAsync(p, cts.Token); } catch { }
                if (_isClosed) return;
                statusTxt.Foreground = Theme.Green;
                statusTxt.Text = $"Connected ✓ {(r.Text.Length > 40 ? r.Text[..40] : r.Text).Trim()}" + (synced > 0 ? $" (+{synced} models)" : "");
                keyHint.Text = "Status: Configured ✓";
            }
            catch (Exception ex) { if (!_isClosed) { statusTxt.Foreground = Theme.Red; statusTxt.Text = ex.Message.Length > 220 ? ex.Message[..220] + "…" : ex.Message; } }
        };
        clearKeyBtn.Click += (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            loading = true; keyPwd.Password = ""; keyPlain.Text = ""; p.ApiKey = ""; GoogleAuth.Disconnect(p); RefreshGoogle(p); loading = false;
            statusTxt.Foreground = Theme.Muted; statusTxt.Text = "Cleared key."; MarkDirty();
        };

        nameBox.TextChanged += (s, _) => SaveField(s);
        openAiRadio.Checked += (s, _) => SaveField(s);
        anthropicRadio.Checked += (s, _) => SaveField(s);
        urlBox.TextChanged += (s, _) => SaveField(s);
        modelBox.TextChanged += (s, _) => SaveField(s);
        keyPwd.PasswordChanged += (s, _) => SaveField(s);
        keyPlain.TextChanged += (s, _) => SaveField(s);
        needsKeyBox.Checked += (s, _) => SaveField(s);
        needsKeyBox.Unchecked += (s, _) => SaveField(s);
        gClientBox.TextChanged += (s, _) => SaveField(s);
        gSecretBox.PasswordChanged += (s, _) => SaveField(s);
        gProjBox.TextChanged += (s, _) => SaveField(s);
        headersBox.TextChanged += (s, _) => SaveField(s);
        timeoutBox.TextChanged += (s, _) => SaveField(s);
        retriesBox.TextChanged += (s, _) => SaveField(s);
        concBox.TextChanged += (s, _) => SaveField(s);
        streamBox.Checked += (s, _) => SaveField(s);
        streamBox.Unchecked += (s, _) => SaveField(s);
        fbProvBox.SelectionChanged += (s, _) => SaveField(s);
        fbModelBox.TextChanged += (s, _) => SaveField(s);

        // Assemble right details
        rightStack.Children.Add(new TextBlock { Text = "Providers & API Keys", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });

        var modelRow = new DockPanel(); DockPanel.SetDock(manageModelsBtn, Dock.Right); modelRow.Children.Add(manageModelsBtn); modelRow.Children.Add(modelBox);
        var keyRow = new DockPanel(); DockPanel.SetDock(revealBtn, Dock.Right); var keyInputs = new Grid(); keyInputs.Children.Add(keyPwd); keyInputs.Children.Add(keyPlain);
        keyRow.Children.Add(revealBtn); keyRow.Children.Add(keyInputs);
        var radioRow = new StackPanel { Orientation = Orientation.Horizontal }; radioRow.Children.Add(openAiRadio); radioRow.Children.Add(anthropicRadio);

        rightStack.Children.Add(_ui.Group("Profile & Credentials", null,
            Labeled("Profile name", nameBox),
            Labeled("API style", radioRow),
            Labeled("Base URL", urlBox),
            Labeled("Active model", modelRow),
            googleCard,
            Labeled("API key (encrypted on disk)", keyRow),
            needsKeyBox,
            keyHint
        ));

        var numGrid = new Grid();
        numGrid.ColumnDefinitions.Add(new ColumnDefinition()); numGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        numGrid.ColumnDefinitions.Add(new ColumnDefinition()); numGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        numGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var ng1 = Labeled("Timeout (sec)", timeoutBox); var ng2 = Labeled("Retries", retriesBox); var ng3 = Labeled("Max concurrent", concBox);
        Grid.SetColumn(ng2, 2); Grid.SetColumn(ng3, 4); numGrid.Children.Add(ng1); numGrid.Children.Add(ng2); numGrid.Children.Add(ng3);

        var fbRow = new StackPanel { Orientation = Orientation.Horizontal };
        fbRow.Children.Add(fbProvBox); fbRow.Children.Add(new TextBlock { Text = "  Model: ", VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Muted }); fbRow.Children.Add(fbModelBox);

        rightStack.Children.Add(_ui.CollapsibleGroup("Advanced Connection & Fallbacks", "Streaming, concurrency, custom headers, fallbacks", false,
            streamBox,
            numGrid,
            Labeled("Fallback provider & model", fbRow),
            Labeled("Custom HTTP headers (Header: value)", headersBox)
        ));

        var actRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 16) };
        actRow.Children.Add(testBtn); actRow.Children.Add(clearKeyBtn); actRow.Children.Add(statusTxt);
        rightStack.Children.Add(actRow);

        ProvidersTabHost.Children.Add(grid);
        list.SelectedItem = items.FirstOrDefault(p => p.Name == (preselectProvider ?? _work.ActiveProvider)) ?? items.FirstOrDefault();
    }

    static StackPanel Labeled(string label, UIElement ctrl)
    {
        var sp = new StackPanel();
        var t = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        sp.Children.Add(t);
        sp.Children.Add(ctrl);
        return sp;
    }

    // =========================================================================
    // 3. MODELS
    // =========================================================================
    FrameworkElement BuildModelsPage()
    {
        var sp = _ui.CreatePage("models", "Models", "Model defaults, local runtimes (Ollama, LM Studio, llama.cpp, vLLM, Jan), per-model tuning parameters, and aliases.", () =>
        {
            _work.ModelConfigs.Clear();
            _work.ModelAliases.Clear();
            _work.DefaultFallbackModel = "";
            RebuildAllPages();
            SelectSection("models");
            MarkDirty();
        });

        var p = _work.Active();
        var modelSelector = new ComboBox { Width = 260, Margin = new Thickness(0, 0, 0, 10) };

        void RefreshGlobalModelLists(ComboBox activeModelDrop)
        {
            var cur = _work.Active();
            var list = cur.Models.Count > 0 ? cur.Models : new List<string> { cur.Model };
            activeModelDrop.Items.Clear();
            foreach (var item in list) activeModelDrop.Items.Add(item);
            activeModelDrop.SelectedItem = cur.Model;
            if (activeModelDrop.SelectedIndex < 0 && activeModelDrop.Items.Count > 0) activeModelDrop.SelectedIndex = 0;

            var prevSel = modelSelector.SelectedItem?.ToString();
            modelSelector.Items.Clear();
            foreach (var m in _work.Providers.SelectMany(x => x.Models).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                modelSelector.Items.Add(m);
            modelSelector.SelectedItem = prevSel != null && modelSelector.Items.Contains(prevSel) ? prevSel : cur.Model;
            if (modelSelector.SelectedIndex < 0 && modelSelector.Items.Count > 0) modelSelector.SelectedIndex = 0;
        }

        var activeProvDrop = new ComboBox { Width = 220 };
        foreach (var pr in _work.Providers) activeProvDrop.Items.Add(pr.Name);
        activeProvDrop.SelectedItem = p.Name;

        var activeModelDrop = new ComboBox { Width = 260 };
        RefreshGlobalModelLists(activeModelDrop);

        activeProvDrop.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            if (activeProvDrop.SelectedItem is string pname)
            {
                _work.ActiveProvider = pname;
                RefreshGlobalModelLists(activeModelDrop);
                MarkDirty();
            }
        };
        activeModelDrop.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            if (activeModelDrop.SelectedItem is string mname && !string.IsNullOrWhiteSpace(mname))
            {
                _work.Active().Model = mname;
                _work.Active().NormalizeModels();
                MarkDirty();
            }
        };

        FrameworkElement WrapRow(string label, string desc, UIElement ctrl)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = label, FontSize = 13.5, FontWeight = FontWeights.Medium });
            left.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(ctrl, 1);
            if (ctrl is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(left); g.Children.Add(ctrl);
            _ui.SearchIndex.Add(new SettingSearchItem("models", "Models", label, desc, g));
            return g;
        }

        sp.Children.Add(_ui.Group("Default & Fallback", null,
            WrapRow("Active provider", "Switch active cloud or local runtime.", activeProvDrop),
            WrapRow("Active default model", $"Selected model on the active provider.", activeModelDrop),
            _ui.TextRow("models", "Models", "Global fallback model", "Used automatically if the primary model fails.",
                _work.DefaultFallbackModel, v => _work.DefaultFallbackModel = v.Trim())
        ));

        // -----------------------------------------------------------------
        // LOCAL RUNTIMES (Ollama, LM Studio, llama.cpp, vLLM, Jan, etc.)
        // -----------------------------------------------------------------
        var localHost = new StackPanel();
        var scanStatus = new TextBlock { Text = "Click \"Scan Local Servers\" to detect running Ollama, LM Studio, or llama.cpp instances.", FontSize = 12, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var probeCache = new Dictionary<string, (bool online, List<string> models, string summary)>(StringComparer.OrdinalIgnoreCase);

        void SyncProviderDrop()
        {
            _building = true;
            var curName = _work.ActiveProvider;
            activeProvDrop.Items.Clear();
            foreach (var pr in _work.Providers) activeProvDrop.Items.Add(pr.Name);
            activeProvDrop.SelectedItem = curName;
            RefreshGlobalModelLists(activeModelDrop);
            _building = false;
        }

        void RebuildLocalCards()
        {
            localHost.Children.Clear();
            // Build combined list: existing local providers + presets not yet added
            var entries = new List<(ProviderProfile profile, bool isInstalled)>();
            foreach (var existing in _work.Providers.Where(x => x.IsLocal))
                entries.Add((existing, true));
            foreach (var preset in ProviderPresets.LocalPresets())
            {
                if (!_work.Providers.Any(x => string.Equals(x.Name, preset.Name, StringComparison.OrdinalIgnoreCase)))
                    entries.Add((preset.Clone(), false));
            }

            foreach (var (prof, installed) in entries)
            {
                var item = prof;
                bool isAdded = installed;
                bool isActive = string.Equals(_work.ActiveProvider, item.Name, StringComparison.OrdinalIgnoreCase);
                probeCache.TryGetValue(item.Name, out var cached);

                var card = new StackPanel();
                var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

                var useBtn = new Button
                {
                    Content = isActive ? "✓ Active" : "Use Model",
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                if (!isActive) useBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");

                var fetchBtn = new Button
                {
                    Content = "Detect / Fetch",
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(6, 0, 0, 0)
                };

                DockPanel.SetDock(useBtn, Dock.Right);
                DockPanel.SetDock(fetchBtn, Dock.Right);
                topRow.Children.Add(useBtn);
                topRow.Children.Add(fetchBtn);

                var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                titleStack.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });

                string badgeText = cached.summary ?? (isActive ? "Active" : (isAdded ? "Configured (no key needed)" : "Preset"));
                Brush badgeColor = cached.online ? Theme.Green : (isActive ? Theme.Accent : Theme.Muted);
                titleStack.Children.Add(new TextBlock
                {
                    Text = "  •  " + badgeText,
                    FontSize = 11.5,
                    Foreground = badgeColor,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                topRow.Children.Add(titleStack);
                card.Children.Add(topRow);

                var ctrlGrid = new Grid();
                ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
                ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

                var urlBox = new TextBox { Text = item.BaseUrl, FontFamily = Theme.Mono, FontSize = 12, ToolTip = "Local OpenAI-compatible or Ollama Base URL" };
                urlBox.TextChanged += (_, _) => { item.BaseUrl = urlBox.Text.Trim(); if (isAdded) MarkDirty(); };

                var modelDrop = new ComboBox { FontSize = 12, IsEditable = true, ToolTip = "Select or type local model ID (e.g. qwen2.5-coder:7b)" };
                var modelChoices = cached.models is { Count: > 0 }
                    ? cached.models
                    : (item.Models ?? new List<string>());
                foreach (var m in modelChoices.Distinct()) modelDrop.Items.Add(m);
                modelDrop.Text = !string.IsNullOrWhiteSpace(item.Model) && modelChoices.Contains(item.Model)
                    ? item.Model
                    : (modelChoices.FirstOrDefault() ?? item.Model);
                modelDrop.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
                {
                    var typed = modelDrop.Text?.Trim() ?? "";
                    if (typed.Length > 0 && typed != item.Model)
                    {
                        item.Model = typed;
                        if (isAdded) MarkDirty();
                    }
                }));

                Grid.SetColumn(urlBox, 0); Grid.SetColumn(modelDrop, 2);
                ctrlGrid.Children.Add(urlBox); ctrlGrid.Children.Add(modelDrop);
                card.Children.Add(ctrlGrid);

                ProviderProfile EnsureRegistered()
                {
                    var live = _work.Providers.FirstOrDefault(x => string.Equals(x.Name, item.Name, StringComparison.OrdinalIgnoreCase));
                    if (live == null)
                    {
                        live = item.Clone();
                        live.NeedsKey = false;
                        _work.Providers.Add(live);
                    }
                    live.BaseUrl = urlBox.Text.Trim();
                    live.NeedsKey = false;
                    var chosen = modelDrop.Text?.Trim();
                    foreach (string ch in modelDrop.Items.Cast<object>().Select(o => o?.ToString() ?? ""))
                        if (!string.IsNullOrWhiteSpace(ch) && !live.Models.Contains(ch, StringComparer.OrdinalIgnoreCase))
                            live.Models.Add(ch);
                    if (!string.IsNullOrWhiteSpace(chosen)) live.Model = chosen;
                    live.NormalizeModels();
                    return live;
                }

                fetchBtn.Click += async (_, _) =>
                {
                    fetchBtn.IsEnabled = false;
                    fetchBtn.Content = "Checking…";
                    try
                    {
                        item.BaseUrl = urlBox.Text.Trim();
                        var res = await ModelLimits.ProbeLocalAsync(item, CancellationToken.None);
                        if (_isClosed) return;
                        probeCache[item.Name] = res;
                        if (res.online && res.models.Count > 0)
                        {
                            var live = EnsureRegistered();
                            foreach (var dm in res.models)
                                if (!live.Models.Contains(dm, StringComparer.OrdinalIgnoreCase)) live.Models.Add(dm);
                            if (!res.models.Contains(live.Model, StringComparer.OrdinalIgnoreCase))
                                live.Model = res.models[0];
                            live.NormalizeModels();
                            SyncProviderDrop();
                            MarkDirty();
                        }
                        RebuildLocalCards();
                        ShowToast(res.online ? $"{item.Name}: {res.detail}" : $"{item.Name} not reachable at {item.BaseUrl}", !res.online);
                    }
                    catch (Exception ex) { if (!_isClosed) ShowToast(ex.Message, true); }
                    finally { if (!_isClosed) { fetchBtn.IsEnabled = true; fetchBtn.Content = "Detect / Fetch"; } }
                };

                useBtn.Click += (_, _) =>
                {
                    var live = EnsureRegistered();
                    _work.ActiveProvider = live.Name;
                    SyncProviderDrop();
                    MarkDirty();
                    RebuildLocalCards();
                    ShowToast($"Switched active model to {live.Model} ({live.Name}).");
                };

                var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Child = card };
                b.SetResourceReference(Border.BackgroundProperty, "Card");
                b.SetResourceReference(Border.BorderBrushProperty, isActive ? "Accent" : "Border");
                localHost.Children.Add(b);
            }
        }

        RebuildLocalCards();

        var scanBtn = new Button { Content = "Scan Local Servers", Style = (Style)Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(12, 6, 12, 6) };
        scanBtn.Click += async (_, _) =>
        {
            scanBtn.IsEnabled = false;
            scanStatus.Text = "Probing Ollama (:11434), LM Studio (:1234), llama.cpp (:8080), vLLM (:8000), Jan (:1337), KoboldCpp (:5001)…";
            try
            {
                var targets = _work.Providers.Where(x => x.IsLocal)
                    .Concat(ProviderPresets.LocalPresets().Where(lp => !_work.Providers.Any(x => x.Name == lp.Name)))
                    .ToList();

                var results = await Task.WhenAll(targets.Select(async t => (t, await ModelLimits.ProbeLocalAsync(t, CancellationToken.None))));
                if (_isClosed) return;
                int onlineCount = 0;
                foreach (var (t, r) in results)
                {
                    probeCache[t.Name] = r;
                    if (r.online)
                    {
                        onlineCount++;
                        var live = _work.Providers.FirstOrDefault(x => string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase));
                        if (live == null) { live = t.Clone(); _work.Providers.Add(live); }
                        if (r.models.Count > 0)
                        {
                            foreach (var dm in r.models)
                                if (!live.Models.Contains(dm, StringComparer.OrdinalIgnoreCase)) live.Models.Add(dm);
                            if (string.IsNullOrWhiteSpace(live.Model) || live.Model == "local-model")
                                live.Model = r.models[0];
                        }
                        live.NormalizeModels();
                    }
                }
                if (onlineCount > 0) { SyncProviderDrop(); MarkDirty(); }
                scanStatus.Text = onlineCount > 0
                    ? $"Detected {onlineCount} running local server{(onlineCount == 1 ? "" : "s")}."
                    : "No local servers responded on default ports. Start Ollama / LM Studio or add a custom URL below.";
                RebuildLocalCards();
            }
            catch (Exception ex) { if (!_isClosed) scanStatus.Text = "Scan error: " + ex.Message; }
            finally { if (!_isClosed) scanBtn.IsEnabled = true; }
        };

        var scanRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(scanBtn, Dock.Left);
        scanRow.Children.Add(scanBtn);
        scanRow.Children.Add(scanStatus);

        // Add custom local server row
        var customGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var custName = new TextBox { Text = "Custom Local", FontSize = 12, ToolTip = "Profile name (e.g. TabbyAPI, Aphrodite, llamafile)" };
        var custUrl = new TextBox { Text = "http://localhost:5000/v1", FontFamily = Theme.Mono, FontSize = 12, ToolTip = "OpenAI-compatible local base URL" };
        var custAddBtn = new Button { Content = "＋ Add Local", Padding = new Thickness(12, 5, 12, 5), FontSize = 12 };
        custAddBtn.Click += async (_, _) =>
        {
            try
            {
                var nm = custName.Text.Trim();
                var url = custUrl.Text.Trim();
                if (string.IsNullOrWhiteSpace(nm) || string.IsNullOrWhiteSpace(url)) return;
                var prof = new ProviderProfile { Name = nm, Kind = ProviderKind.OpenAiCompatible, BaseUrl = url, NeedsKey = false, Model = "local-model" };
                var res = await ModelLimits.ProbeLocalAsync(prof, CancellationToken.None);
                if (_isClosed) return;
                if (res.models.Count > 0) { prof.Models = res.models; prof.Model = res.models[0]; }
                prof.NormalizeModels();
                _work.Providers.RemoveAll(x => string.Equals(x.Name, nm, StringComparison.OrdinalIgnoreCase));
                _work.Providers.Add(prof);
                probeCache[nm] = res;
                SyncProviderDrop();
                MarkDirty();
                RebuildLocalCards();
                ShowToast(res.online ? $"Added '{nm}': {res.detail}" : $"Added '{nm}' (offline at {url} right now)", !res.online);
            }
            catch (Exception ex) { if (!_isClosed) ShowToast(ex.Message, true); }
        };
        Grid.SetColumn(custName, 0); Grid.SetColumn(custUrl, 2); Grid.SetColumn(custAddBtn, 4);
        customGrid.Children.Add(custName); customGrid.Children.Add(custUrl); customGrid.Children.Add(custAddBtn);

        _ui.SearchIndex.Add(new SettingSearchItem("models", "Models", "Ollama LM Studio llama.cpp vLLM Jan KoboldCpp Local Models", "Run local open-weight models without an API key.", localHost));
        sp.Children.Add(_ui.Group("Local Runtimes (Ollama, LM Studio & More)",
            "Connect local OpenAI-compatible servers without an API key. Ollama (/api/tags & /v1) and LM Studio (/v1 & /api/v0) models are auto-detected.",
            scanRow, localHost, Labeled("Add another local OpenAI-compatible runtime", customGrid)));

        // Per-model tuning
        foreach (var m in _work.Providers.SelectMany(x => x.Models).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
            if (!modelSelector.Items.Contains(m)) modelSelector.Items.Add(m);
        if (modelSelector.SelectedIndex < 0 && modelSelector.Items.Count > 0) modelSelector.SelectedIndex = 0;

        var tuningHost = new StackPanel();
        void RenderTuning()
        {
            tuningHost.Children.Clear();
            var m = modelSelector.SelectedItem?.ToString() ?? p.Model;
            if (string.IsNullOrWhiteSpace(m)) return;
            var owner = _work.Providers.FirstOrDefault(x => x.Models.Contains(m)) ?? p;
            if (!_work.ModelConfigs.TryGetValue(m, out var cfg))
            {
                cfg = new ModelTuning();
                _work.ModelConfigs[m] = cfg;
            }

            bool supTemp = ModelLimits.SupportsTemperature(owner, m);
            bool supTopP = ModelLimits.SupportsTopP(owner, m);
            bool supStops = ModelLimits.SupportsStopSequences(owner, m);
            bool supThink = ModelLimits.SupportsThinkingBudget(owner, m);
            var efforts = ModelLimits.SupportedEfforts(owner, m);

            if (supTemp)
                tuningHost.Children.Add(_ui.SliderRow("models", "Models", "Temperature", "Sampling randomness (0 = deterministic, 2 = creative).",
                    0, 2, 0.1, cfg.Temperature ?? 0.7, v => v.ToString("0.0"), v => cfg.Temperature = Math.Round(v, 2)));
            else
                tuningHost.Children.Add(new TextBlock { Text = "Temperature: Not supported by this reasoning model.", Foreground = Theme.Muted, FontSize = 12, Margin = new Thickness(0, 4, 0, 6) });

            if (supTopP)
                tuningHost.Children.Add(_ui.SliderRow("models", "Models", "Top-P", "Nucleus sampling cutoff.",
                    0.05, 1.0, 0.05, cfg.TopP ?? 1.0, v => v.ToString("0.00"), v => cfg.TopP = Math.Round(v, 2)));

            tuningHost.Children.Add(_ui.TextRow("models", "Models", "Max output tokens", "Leave blank for provider default.",
                cfg.MaxOutputTokens?.ToString() ?? "", v => cfg.MaxOutputTokens = int.TryParse(v, out int n) ? Math.Clamp(n, 64, 128000) : null, width: 120));

            tuningHost.Children.Add(_ui.TextRow("models", "Models", "Context window override", $"Detected default: {ModelLimits.ContextWindow(owner, m):N0} tokens.",
                cfg.ContextWindowOverride?.ToString() ?? "", v => cfg.ContextWindowOverride = int.TryParse(v, out int n) ? Math.Clamp(n, 2048, 2_000_000) : null, width: 120));

            if (efforts.Count > 0)
                tuningHost.Children.Add(_ui.DropdownRow("models", "Models", "Model reasoning effort override", "Overrides global effort for this model.",
                    new[] { "(Use global)" }.Concat(efforts.Select(e => e.Id)),
                    string.IsNullOrEmpty(cfg.ReasoningEffort) ? "(Use global)" : cfg.ReasoningEffort,
                    v => cfg.ReasoningEffort = v == "(Use global)" ? "" : v));

            if (supThink)
                tuningHost.Children.Add(_ui.TextRow("models", "Models", "Thinking budget tokens", "Explicit Anthropic thinking token budget (0 = follow effort).",
                    cfg.ThinkingBudget?.ToString() ?? "", v => cfg.ThinkingBudget = int.TryParse(v, out int n) ? Math.Clamp(n, 0, 64000) : null, width: 120));

            if (supStops)
                tuningHost.Children.Add(_ui.ListEditorRow("models", "Models", "Stop sequences", "Strings that stop generation when emitted.", cfg.StopSequences, "e.g. </answer>"));

            tuningHost.Children.Add(_ui.TextRow("models", "Models", "Model-specific fallback", "Optional fallback model ID when this model fails.",
                cfg.FallbackModel, v => cfg.FallbackModel = v.Trim()));
        }

        modelSelector.SelectionChanged += (_, _) => RenderTuning();
        RenderTuning();

        var tuneContainer = new StackPanel();
        var mSelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        mSelRow.Children.Add(new TextBlock { Text = "Configure model: ", VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Muted, Margin = new Thickness(0, 0, 8, 0) });
        mSelRow.Children.Add(modelSelector);
        var addModBtn = new Button { Content = "Add / fetch models…", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5), FontSize = 12 };
        addModBtn.Click += (_, _) =>
        {
            if (_isClosed) return;
            var dlg = new AddModelWindow(_work) { Owner = this };
            dlg.ShowDialog();
            if (_isClosed) return;
            if (dlg.Changed)
            {
                RebuildAllPages();
                SelectSection("models");
                MarkDirty();
            }
        };
        mSelRow.Children.Add(addModBtn);
        tuneContainer.Children.Add(mSelRow);
        tuneContainer.Children.Add(tuningHost);

        sp.Children.Add(_ui.Group("Per-Model Parameters", "Unsupported parameters are automatically hidden per model.", tuneContainer));

        // Model aliases
        var aliasBox = new TextBox
        {
            AcceptsReturn = true, Height = 80, FontFamily = Theme.Mono, FontSize = 12.5,
            Text = string.Join(Environment.NewLine, _work.ModelAliases.Select(kv => $"{kv.Key}={kv.Value}"))
        };
        aliasBox.TextChanged += (_, _) =>
        {
            _work.ModelAliases.Clear();
            foreach (var line in aliasBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) _work.ModelAliases[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            MarkDirty();
        };
        sp.Children.Add(_ui.Group("Model Aliases", "Map shorthand names to full model IDs (one per line: alias=model-id, e.g. fast=gemini-2.5-flash).", aliasBox));

        return sp;
    }

    // =========================================================================
    // 4. AGENT BEHAVIOR
    // =========================================================================
    FrameworkElement BuildAgentPage()
    {
        var sp = _ui.CreatePage("agent", "Agent Behavior", "Control agent loop limits, reasoning, parallel execution, and instructions.", () =>
        {
            _work.Agent = new AgentSettings();
            _work.MaxSteps = 40;
            RebuildAllPages();
            SelectSection("agent");
            MarkDirty();
        });

        var a = _work.Agent;
        sp.Children.Add(_ui.Group("Execution Limits", null,
            _ui.SliderRow("agent", "Agent Behavior", "Maximum agent iterations", "Max LLM reasoning turns per user request.",
                5, 200, 5, a.MaxIterations, v => ((int)v).ToString(), v => { a.MaxIterations = (int)v; _work.MaxSteps = (int)v; }),
            _ui.SliderRow("agent", "Agent Behavior", "Maximum tool calls per turn", "Safety cap on total tool invocations in one run.",
                1, 250, 5, a.MaxToolCallsPerTurn, v => ((int)v).ToString(), v => a.MaxToolCallsPerTurn = (int)v),
            _ui.SliderRow("agent", "Agent Behavior", "Agent run timeout (seconds)", "Overall wall-clock timeout for one task run.",
                30, 1800, 30, a.AgentTimeoutSeconds, v => $"{(int)v}s", v => a.AgentTimeoutSeconds = (int)v),
            _ui.ToggleRow("agent", "Agent Behavior", "Parallel read-only tool execution", "Execute multiple read/search tools concurrently.",
                a.ParallelReadOnlyTools, v => a.ParallelReadOnlyTools = v),
            _ui.ToggleRow("agent", "Agent Behavior", "Automatic task continuation", "Continue automatically if a model hits max output length.",
                a.AutoContinueOnLimit, v => a.AutoContinueOnLimit = v),
            _ui.ToggleRow("agent", "Agent Behavior", "Automatic retries on transient errors", "Retry rate-limit (429) or gateway failures with backoff.",
                a.AutoRetryTransient, v => a.AutoRetryTransient = v),
            _ui.ToggleRow("agent", "Agent Behavior", "Enable agent thinking / reasoning", "When off, suppresses extended thinking budgets.",
                a.EnableThinking, v => a.EnableThinking = v)
        ));

        sp.Children.Add(_ui.Group("Instructions", null,
            _ui.ToggleRow("agent", "Agent Behavior", "Load AGENTS.md & .cindercode/instructions.md", "Automatically read project instruction files from the workspace.",
                a.LoadAgentsMd, v => a.LoadAgentsMd = v),
            _ui.TextRow("agent", "Agent Behavior", "Global agent instructions", "Applied across all projects and sessions.",
                a.GlobalInstructions, v => a.GlobalInstructions = v, width: 360, multiline: true),
            _ui.TextRow("agent", "Agent Behavior", "Project / custom instructions", "Additional coding rules appended to the system prompt.",
                a.CustomInstructions, v => { a.CustomInstructions = v; _work.CustomInstructions = v; }, width: 360, multiline: true)
        ));

        return sp;
    }

    // =========================================================================
    // 5. CONTEXT & MEMORY
    // =========================================================================
    FrameworkElement BuildContextPage()
    {
        var sp = _ui.CreatePage("context", "Context & Memory", "Manage context window limits, auto-compression, pinned files, and ignore rules.", () =>
        {
            _work.Agent.MaxConversationContextTokens = 128_000;
            _work.Agent.AutoSummarizeContext = true;
            _work.Agent.AutoCompressContext = true;
            _work.Agent.CompressThresholdPercent = 80;
            _work.Agent.CustomContextFiles.Clear();
            _work.Agent.IgnorePatterns = new() { "node_modules", ".git", "bin", "obj", "dist", ".vs" };
            RebuildAllPages();
            SelectSection("context");
            MarkDirty();
        });

        var a = _work.Agent;
        sp.Children.Add(_ui.Group("Context Management", null,
            _ui.SliderRow("context", "Context & Memory", "Maximum conversation context", "Token cap before compression triggers.",
                8000, 1_000_000, 8000, a.MaxConversationContextTokens, v => ModelLimits.FormatTokens((long)v), v => a.MaxConversationContextTokens = (int)v),
            _ui.ToggleRow("context", "Context & Memory", "Automatic context compression", "Trim verbose older tool outputs when approaching limit.",
                a.AutoCompressContext, v => a.AutoCompressContext = v),
            _ui.ToggleRow("context", "Context & Memory", "Automatic conversation summaries", "Summarize older turns when context exceeds threshold.",
                a.AutoSummarizeContext, v => a.AutoSummarizeContext = v),
            _ui.SliderRow("context", "Context & Memory", "Compression threshold (%)", "Trigger compression when context reaches this fill.",
                40, 95, 5, a.CompressThresholdPercent, v => $"{(int)v}%", v => a.CompressThresholdPercent = (int)v)
        ));

        sp.Children.Add(_ui.Group("Pinned Files & Ignore Rules", null,
            _ui.ListEditorRow("context", "Context & Memory", "Custom context files", "Full file paths always injected into the system prompt.",
                a.CustomContextFiles, @"C:\path\to\ARCHITECTURE.md"),
            _ui.ListEditorRow("context", "Context & Memory", "Ignore patterns / excluded directories", "Directories skipped by list_dir, glob, and grep.",
                a.IgnorePatterns, "e.g. coverage")
        ));

        var dbgBtn = new Button { Content = "Open Context Debugger", HorizontalAlignment = HorizontalAlignment.Left };
        dbgBtn.Click += (_, _) => SelectSection("inspector");
        sp.Children.Add(_ui.Group("Debugger", "Inspect the exact system prompt, AGENTS.md, and messages sent to the model.", dbgBtn));

        return sp;
    }

    // =========================================================================
    // 6. PERMISSIONS & SECURITY
    // =========================================================================
    FrameworkElement BuildPermissionsPage()
    {
        var sp = _ui.CreatePage("permissions", "Permissions & Security", "Granular tool policies, workspace isolation, trusted folders, and destructive command guards.", () =>
        {
            _work.Permissions = new PermissionSettings();
            _work.AutoAcceptEdits = false;
            _work.AutoApproveCommands = false;
            RebuildAllPages();
            SelectSection("permissions");
            MarkDirty();
        });

        var p = _work.Permissions;
        string[] choices = { "Allow", "Ask", "Deny" };
        FrameworkElement PermDrop(string title, string desc, PermissionAction cur, Action<PermissionAction> set) =>
            _ui.DropdownRow("permissions", "Permissions & Security", title, desc, choices, cur.ToString(),
                v => { if (Enum.TryParse<PermissionAction>(v, out var act)) set(act); }, width: 120);

        sp.Children.Add(_ui.Group("Safety Guardrails", null,
            _ui.ToggleRow("permissions", "Permissions & Security", "Read-only mode", "Blocks all file writes, deletes, terminal edits, and git commits.",
                p.ReadOnlyMode, v => p.ReadOnlyMode = v),
            _ui.ToggleRow("permissions", "Permissions & Security", "Restrict to workspace", "Deny file access outside the project folder & trusted dirs.",
                p.RestrictToWorkspace, v => p.RestrictToWorkspace = v),
            _ui.ToggleRow("permissions", "Permissions & Security", "Ask before accessing outside workspace", "Prompt if a tool targets a path outside the workspace.",
                p.AskOutsideWorkspace, v => p.AskOutsideWorkspace = v),
            _ui.ToggleRow("permissions", "Permissions & Security", "Dangerous command protection", "Always ask before destructive commands (rm -rf, format, git reset --hard).",
                p.DangerousCommandProtection, v => p.DangerousCommandProtection = v),
            _ui.ListEditorRow("permissions", "Permissions & Security", "Trusted directories", "Additional folders treated as safe alongside the workspace.",
                p.TrustedDirectories, @"C:\shared\libs")
        ));

        sp.Children.Add(_ui.Group("Capability Policies", "Configure individual Allow / Ask / Deny rules per capability.",
            PermDrop("File reading", "read_file, list_dir, glob, grep", p.FileRead, v => p.FileRead = v),
            PermDrop("File creation", "write_file on new files", p.FileCreate, v => p.FileCreate = v),
            PermDrop("File modification", "edit_file and overwriting files", p.FileModify, v => { p.FileModify = v; _work.AutoAcceptEdits = v == PermissionAction.Allow; }),
            PermDrop("File deletion", "delete_file tool", p.FileDelete, v => p.FileDelete = v),
            PermDrop("Terminal execution", "run_command and terminal_exec", p.TerminalExec, v => { p.TerminalExec = v; _work.AutoApproveCommands = v == PermissionAction.Allow; }),
            PermDrop("External script execution", "Running .ps1 / .bat / .sh scripts", p.ExternalScripts, v => p.ExternalScripts = v),
            PermDrop("Browser access", "Agent inspection, clicks, screenshots", p.BrowserAccess, v => p.BrowserAccess = v),
            PermDrop("Browser localhost", "Navigating to http://localhost / 127.0.0.1", p.BrowserLocalhost, v => p.BrowserLocalhost = v),
            PermDrop("Browser external navigation", "Navigating to external websites", p.BrowserExternalNav, v => p.BrowserExternalNav = v),
            PermDrop("Network access", "Outbound HTTP/API requests", p.NetworkAccess, v => p.NetworkAccess = v),
            PermDrop("Git operations", "git_branch and git_commit", p.GitOps, v => p.GitOps = v),
            PermDrop("MCP tools", "Default policy for MCP server tools", p.McpTools, v => p.McpTools = v),
            PermDrop("Custom tools", "Other registered extension tools", p.CustomTools, v => p.CustomTools = v)
        ));

        return sp;
    }
}
