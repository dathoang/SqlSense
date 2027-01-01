using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Data.SqlClient;
using SqlSense.Data.Connections;
using SqlSense.Schema;

namespace SqlSense.App.Views
{
    /// <summary>The connection manager: saved connections on the left, the selected one's details on the right.</summary>
    internal sealed class ConnectionDialog : Window
    {
        private readonly AppState _state;
        private readonly ListBox _list = Ui.List(new ListBox { Width = 192, FontSize = Ui.Text, CornerRadius = Ui.Radius, BorderThickness = new Thickness(1) });
        private readonly TextBox _name = Ui.Field(new TextBox { PlaceholderText = "dev" });
        private readonly TextBox _server = Ui.Field(new TextBox { PlaceholderText = "host or host,port" });
        private readonly TextBox _database = Ui.Field(new TextBox { PlaceholderText = "(login default)" });
        private readonly ComboBox _auth = Ui.Field(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
        private readonly TextBox _user = Ui.Field(new TextBox());
        private readonly TextBox _password = Ui.Field(new TextBox { PasswordChar = '•', PlaceholderText = "kept in the keyring" });
        private readonly CheckBox _trust = new CheckBox { Content = "Trust the server certificate (local or self-signed servers)" };
        private readonly CheckBox _default = new CheckBox { Content = "Default connection" };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small, Opacity = Ui.Muted };
        private readonly Button _test = Ui.DialogButton("Test");
        private readonly Button _save = Ui.DialogButton("Save", primary: true);
        private readonly Button _remove = Ui.DialogButton("Remove");
        private string _editing;
        private bool _plainAllowed;
        private SqlConnectionStringBuilder _extras = new SqlConnectionStringBuilder();

        /// <summary>The connection last saved here, for the caller to select.</summary>
        public string SavedName { get; private set; }

        public ConnectionDialog(AppState state)
        {
            _state = state;
            Title = "Connections";
            Width = 720;
            Height = 460;
            Ui.Dialog(this);
            Ui.Paint(_list, Border.BorderBrushProperty, Ui.Line);
            _save.IsDefault = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _auth.Items.Add("SQL Server login");
            _auth.Items.Add("Windows / Kerberos");
            _auth.SelectedIndex = 0;
            _auth.SelectionChanged += (s, e) => _user.IsEnabled = _password.IsEnabled = _auth.SelectedIndex == 0;

            var form = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,*,Auto"), Margin = new Thickness(Ui.Space4, 0, 0, 0) };
            void Row(int row, string label, Control control)
            {
                var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(text, row);
                form.Children.Add(text);
                control.Margin = new Thickness(0, Ui.Space1);
                Grid.SetRow(control, row);
                Grid.SetColumn(control, 1);
                form.Children.Add(control);
            }
            Row(0, "Name", _name);
            Row(1, "Server", _server);
            Row(2, "Database", _database);
            Row(3, "Sign in with", _auth);
            Row(4, "Login", _user);
            Row(5, "Password", _password);
            Row(6, "", _trust);
            Row(7, "", _default);
            Grid.SetRow(_status, 8);
            Grid.SetColumnSpan(_status, 2);
            _status.Margin = new Thickness(0, Ui.Space2);
            form.Children.Add(_status);

            var save = _save;
            var close = Ui.DialogButton("Close");
            close.IsCancel = true;
            save.Click += async (s, e) => await Guarded(SaveAsync);
            close.Click += (s, e) => Close();
            _test.Click += async (s, e) => await Guarded(TestAsync);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space2, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(_test);
            buttons.Children.Add(save);
            buttons.Children.Add(close);
            Grid.SetRow(buttons, 9);
            Grid.SetColumnSpan(buttons, 2);
            form.Children.Add(buttons);

            var add = Ui.DialogButton("New");
            var remove = _remove;
            add.Click += (s, e) =>
            {
                _list.SelectedItem = null;
                Show(null);
                _name.Focus();
            };
            remove.Click += async (s, e) => await Guarded(RemoveAsync);
            var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space2, Margin = new Thickness(0, Ui.Space2, 0, 0) };
            listButtons.Children.Add(add);
            listButtons.Children.Add(remove);
            var left = new DockPanel();
            DockPanel.SetDock(listButtons, Dock.Bottom);
            left.Children.Add(listButtons);
            left.Children.Add(_list);
            _list.SelectionChanged += (s, e) =>
            {
                if (_list.SelectedItem is string name) Show(name);
            };

            var root = new DockPanel { Margin = new Thickness(Ui.Space4) };
            DockPanel.SetDock(left, Dock.Left);
            root.Children.Add(left);
            root.Children.Add(form);
            Content = root;

            // As the file is now: another window or program may have changed connections since the app started.
            state.ReloadConnections();
            FillList(state.DefaultConnectionName);
            if (_list.SelectedItem == null) Show(null);
        }

        private void FillList(string select)
        {
            _list.Items.Clear();
            foreach (var name in _state.ConnectionNames) _list.Items.Add(name);
            _list.SelectedItem = _list.Items.OfType<string>().FirstOrDefault(n => string.Equals(n, select, StringComparison.OrdinalIgnoreCase));
        }

        private void Show(string name)
        {
            _editing = name;
            _plainAllowed = false;
            _status.Text = "";
            _extras = new SqlConnectionStringBuilder();
            if (name == null || !_state.Connections.Connections.TryGetValue(name, out var connectionString))
            {
                _name.Text = _server.Text = _database.Text = _user.Text = _password.Text = "";
                _auth.SelectedIndex = 0;
                _trust.IsChecked = false;
                _default.IsChecked = !_state.ConnectionNames.Any();
                return;
            }
            try
            {
                _extras = new SqlConnectionStringBuilder(connectionString);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is KeyNotFoundException)
            {
                _status.Text = "This saved connection string can't be read: " + ex.Message;
            }
            _name.Text = name;
            _server.Text = _extras.DataSource;
            _database.Text = _extras.InitialCatalog;
            _auth.SelectedIndex = _extras.IntegratedSecurity ? 1 : 0;
            _user.Text = _extras.UserID;
            _password.Text = _extras.Password;
            _trust.IsChecked = _extras.TrustServerCertificate;
            _default.IsChecked = string.Equals(_state.DefaultConnectionName, name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The form as a connection string; options the form doesn't show (Encrypt, timeouts…) are kept.</summary>
        private string Build(out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(_server.Text))
            {
                error = "Server is required.";
                return null;
            }
            var builder = new SqlConnectionStringBuilder(_extras.ConnectionString)
            {
                DataSource = _server.Text.Trim(),
                InitialCatalog = (_database.Text ?? "").Trim(),
                IntegratedSecurity = _auth.SelectedIndex == 1,
                TrustServerCertificate = _trust.IsChecked == true,
            };
            if (_auth.SelectedIndex == 1)
            {
                builder.Remove("User ID");
                builder.Remove("Password");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_user.Text))
                {
                    error = "Login is required.";
                    return null;
                }
                builder.UserID = _user.Text.Trim();
                builder.Password = _password.Text ?? "";
            }
            return builder.ConnectionString;
        }

        /// <summary>One action at a time, and an unexpected failure ends in the status line, not in a closed dialog.</summary>
        private async Task Guarded(Func<Task> action)
        {
            _save.IsEnabled = _remove.IsEnabled = _test.IsEnabled = false;
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                SqlSense.Diagnostics.Log.Error("Connections dialog", ex);
                _status.Text = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                _save.IsEnabled = _remove.IsEnabled = _test.IsEnabled = true;
            }
        }

        private async Task SaveAsync()
        {
            var name = (_name.Text ?? "").Trim();
            if (name.Length == 0 || name.Any(char.IsWhiteSpace))
            {
                _status.Text = "Give the connection a name without spaces.";
                return;
            }
            var connectionString = Build(out var error);
            if (connectionString == null)
            {
                _status.Text = error;
                return;
            }
            var editing = _editing;
            var renamedFrom = editing != null && !string.Equals(editing, name, StringComparison.OrdinalIgnoreCase) ? editing : null;
            _state.ReloadConnections();
            // A new connection, or a renamed one, must not silently take the place of another with that name.
            if ((editing == null || renamedFrom != null) && _state.Connections.Connections.ContainsKey(name))
            {
                _status.Text = $"There already is a connection named '{name}'. Select it in the list to change it, or choose another name.";
                return;
            }

            // The password goes to the desktop keyring (off the UI thread: the keyring may show its unlock prompt); the
            // file keeps a reference to it. Without a keyring the first Save explains, and a second one keeps the
            // password in the file.
            try
            {
                var plain = connectionString;
                connectionString = await Task.Run(() => SecretStore.Protect(name, plain, renamedFrom));
            }
            catch (SecretStoreException ex)
            {
                if (!_plainAllowed)
                {
                    _plainAllowed = true;
                    _status.Text = "The password can't go into the keyring: " + ex.Message + ". Save again to keep it in the connections file instead (readable by your account only).";
                    return;
                }
            }

            string previous = null;
            var makeDefault = _default.IsChecked == true;
            ConnectionStore saved;
            try
            {
                _state.UpdateConnections(store =>
                {
                    store.Connections.TryGetValue(renamedFrom ?? name, out previous);
                    if (renamedFrom != null)
                    {
                        store.Connections.Remove(renamedFrom);
                        if (string.Equals(store.Default, renamedFrom, StringComparison.OrdinalIgnoreCase)) store.Default = name;
                    }
                    store.Connections[name] = connectionString;
                    if (makeDefault || store.Connections.Count == 1) store.Default = name;
                    else if (string.Equals(store.Default, name, StringComparison.OrdinalIgnoreCase)) store.Default = null;
                });
                saved = _state.Connections;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Could not save: " + ex.Message;
                return;
            }
            // A password the connection no longer uses (it changed to Windows sign-in, say) doesn't stay in the keyring.
            await Task.Run(() => SecretStore.ForgetIfDropped(previous, connectionString, saved));

            SavedName = name;
            FillList(name);
            Show(name);
            _status.Text = SecretStore.NameIn(new SqlConnectionStringBuilder(connectionString).Password) != null
                ? "Saved. The password is in the keyring."
                : "Saved.";
        }

        private async Task RemoveAsync()
        {
            if (!(_list.SelectedItem is string name)) return;
            string removed = null;
            ConnectionStore saved;
            try
            {
                _state.UpdateConnections(store =>
                {
                    store.Connections.TryGetValue(name, out removed);
                    store.Connections.Remove(name);
                    if (string.Equals(store.Default, name, StringComparison.OrdinalIgnoreCase)) store.Default = null;
                });
                saved = _state.Connections;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Could not save: " + ex.Message;
                return;
            }
            await Task.Run(() => SecretStore.ForgetIfDropped(removed, null, saved));
            if (string.Equals(SavedName, name, StringComparison.OrdinalIgnoreCase)) SavedName = null;
            FillList(_state.DefaultConnectionName);
            if (_list.SelectedItem == null) Show(null);
        }

        private async Task TestAsync()
        {
            var connectionString = Build(out var error);
            if (connectionString == null)
            {
                _status.Text = error;
                return;
            }
            var info = SsmsConnectionInfo.FromConnectionString(connectionString, null);
            if (info.Unsupported != null)
            {
                _status.Text = "Not supported: " + info.Unsupported + ".";
                return;
            }
            _status.Text = "Connecting…";
            try
            {
                _status.Text = await Task.Run(() =>
                {
                    var timed = new SqlConnectionStringBuilder(info.ConnectionString);
                    if (timed.ConnectTimeout > 10) timed.ConnectTimeout = 10;
                    using (var cn = new SqlConnection(timed.ConnectionString))
                    {
                        cn.Open();
                        return $"Connected: SQL Server {cn.ServerVersion}, database {cn.Database}.";
                    }
                });
            }
            catch (Exception ex) when (ex is SqlException || ex is InvalidOperationException || ex is ArgumentException)
            {
                _status.Text = "Failed: " + ex.Message;
            }
        }
    }
}
