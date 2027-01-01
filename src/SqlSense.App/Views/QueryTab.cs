using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using SqlSense.App.Data;
using SqlSense.App.Editor;
using SqlSense.Core.Analysis;
using SqlSense.Core.Schema;
using SqlSense.Diagnostics;
using SqlSense.Schema;
using SqlSense.Settings;

namespace SqlSense.App.Views
{
    /// <summary>One query: its editor, its connection (kept open between runs) and its results.</summary>
    internal sealed class QueryTab : Grid, IDisposable
    {
        private readonly AppState _state;
        private readonly QuerySession _session = new QuerySession();
        private readonly ResultsView _results = new ResultsView();
        private string _savedText = "";
        private System.Text.Encoding _encoding;

        public QueryTab(AppState state, string title)
        {
            _state = state;
            Title = title;
            Editor = new SqlEditor(state, SchemaAt);
            Editor.Status += text => Status?.Invoke(text);
            Editor.TextChanged += (s, e) => Changed?.Invoke();
            Editor.LoadDefinition = LoadDefinitionAsync;
            _results.Status += text => Status?.Invoke(text);
            _results.OpenScript += text => OpenScript?.Invoke(text);
            _results.SelectionSummaryChanged += text => SelectionSummary?.Invoke(text);

            Ui.Paint(this, BackgroundProperty, Ui.Surface);
            RowDefinitions = new RowDefinitions("*,Auto,0");
            Children.Add(Editor);
            var splitter = Ui.Splitter(false);
            splitter.IsVisible = false;
            splitter.DragCompleted += (s, e) => RememberSplit();
            SetRow(splitter, 1);
            Children.Add(splitter);
            SetRow(_results, 2);
            _results.IsVisible = false;
            Children.Add(_results);
        }

        public SqlEditor Editor { get; }
        public ResultsView Results => _results;
        public string Title { get; private set; }
        public string FilePath { get; private set; }
        public string ConnectionName { get; private set; }
        public string Database => _session.Database;
        public SsmsConnectionInfo Connection => _session.Info;
        public bool IsRunning { get; private set; }

        /// <summary>The databases of this tab's server, once listed; the toolbar shows them while the tab is in front.</summary>
        public System.Collections.Generic.List<string> Databases { get; set; } = new System.Collections.Generic.List<string>();
        public bool IsModified => Editor.Text != _savedText;

        /// <summary>Title, modified mark or running state changed.</summary>
        public event Action Changed;
        public event Action<string> Status;

        /// <summary>Has the tab's header redrawn (its connection's colour changed).</summary>
        public void RaiseChanged() => Changed?.Invoke();

        /// <summary>A script to open as a new query (an INSERT script made from the results).</summary>
        public event Action<string> OpenScript;

        /// <summary>"N rows selected" for the result in front, or empty: shown apart from <see cref="Status"/>.</summary>
        public event Action<string> SelectionSummary;

        public void UseConnection(string name)
        {
            if (IsRunning) return;
            ConnectionName = name;
            Databases = new System.Collections.Generic.List<string>();
            _session.Use(_state.Resolve(name));
            Preload();
            Changed?.Invoke();
        }

        /// <summary>
        /// On a connection already resolved, under its saved name: a query opened for another one goes where that
        /// one is, whatever the name stands for by now.
        /// </summary>
        public void UseConnection(string name, SsmsConnectionInfo connection)
        {
            if (IsRunning) return;
            ConnectionName = name;
            Databases = new System.Collections.Generic.List<string>();
            _session.Use(connection);
            Preload();
            Changed?.Invoke();
        }

        public void UseDatabase(string database)
        {
            if (IsRunning || string.IsNullOrEmpty(database) || string.Equals(database, _session.Database, StringComparison.OrdinalIgnoreCase)) return;
            _session.ChangeDatabase(database);
            Preload();
            Changed?.Invoke();
        }

        public Task<System.Collections.Generic.List<string>> ListDatabasesAsync() => Task.Run(() => _session.ListDatabases());

        /// <summary>Metadata for suggestions at a position: what is cached now. A miss starts a background load.</summary>
        private DatabaseSchema SchemaAt(int offset)
        {
            if (SchemaSource != null) return SchemaSource();
            var info = _session.Info;
            if (info == null || info.Unsupported != null) return null;
            return SchemaService.Get(info, ScriptText.DatabaseFromUse(Editor.Text, offset) ?? _session.Database);
        }

        /// <summary>The metadata the editor is using now (the database the caret is in); null while none is loaded.</summary>
        public DatabaseSchema CurrentSchema => SchemaAt(Math.Min(Editor.CaretOffset, Editor.Text.Length));

        /// <summary>
        /// The definition of a module (procedure, function, view, trigger) in the database the script is in at
        /// <paramref name="offset"/>; null when there is none to read. Everything that can wait runs in the background.
        /// </summary>
        /// <exception cref="OperationCanceledException">
        /// The query moved to another connection or database while the definition was read: it belongs to where the
        /// query was, not to where it is, so it is dropped (and <see cref="Status"/> says so).
        /// </exception>
        public async Task<string> LoadDefinitionAsync(DbObject obj, int offset)
        {
            var connection = _session.Info;
            var database = DatabaseAt(offset);
            var definition = await LoadDefinitionAsync(obj, ScriptText.DatabaseFromUse(Editor.Text, Math.Min(offset, Editor.Text.Length)));
            if (ReferenceEquals(_session.Info, connection) && string.Equals(DatabaseAt(offset), database, StringComparison.OrdinalIgnoreCase)) return definition;
            Status?.Invoke($"The connection or database changed while {obj.QualifiedName} was loading; its definition was not inserted.");
            throw new OperationCanceledException();
        }

        /// <summary>The database the script is in at a position: the last USE before it, else the query's own.</summary>
        private string DatabaseAt(int offset) =>
            ScriptText.DatabaseFromUse(Editor.Text, Math.Min(Math.Max(offset, 0), Editor.Text.Length)) ?? _session.Database ?? "";

        /// <summary>The definition of a module in <paramref name="database"/> (null: the tab's own).</summary>
        public Task<string> LoadDefinitionAsync(DbObject obj, string database)
        {
            if (DefinitionSource != null) return DefinitionSource(obj, database);
            var info = _session.Info;
            database = database ?? _session.Database;
            if (info == null || info.Unsupported != null) return Task.FromResult<string>(null);
            return Task.Run(() =>
            {
                var connectionString = SchemaService.ConnectionStringFor(info, database, out _);
                return connectionString == null ? null : SchemaLoader.LoadDefinition(connectionString, obj.Schema, obj.Name);
            });
        }

        // What the results shown came from: the connection and database the run started on. Without a run (results
        // put there by a test or the self-check) they count as the query's own.
        private bool _ran;
        private SsmsConnectionInfo _ranOn;
        private string _ranIn;

        public SsmsConnectionInfo ResultsConnection => _ran ? _ranOn : _session.Info;
        public string ResultsDatabase => _ran ? _ranIn : _session.Database;

        /// <summary>The results to come are from where the query is now; a run starts with this.</summary>
        internal void RememberResultsSource()
        {
            _ran = true;
            _ranOn = _session.Info;
            _ranIn = _session.Database;
        }

        /// <summary>For tests: stands in for the metadata of the server.</summary>
        internal Func<DatabaseSchema> SchemaSource { get; set; }

        /// <summary>For tests: stands in for the server when a definition is asked for.</summary>
        internal Func<DbObject, string, Task<string>> DefinitionSource { get; set; }

        private void Preload()
        {
            var info = _session.Info;
            if (info != null && info.Unsupported == null && SqlSenseSettings.Current.Enabled) SchemaService.Get(info, _session.Database);
        }

        // ------------------------------------------------------------------ files

        public void Load(string path)
        {
            var text = SqlSense.Data.Connections.TextFile.Read(path, out var encoding);
            Load(path, text, encoding);
        }

        /// <summary>Shows a file already read: its text, and the encoding it was in.</summary>
        public void Load(string path, string text, System.Text.Encoding encoding)
        {
            // In the file's own encoding, which Save keeps: a script isn't re-encoded by being opened here.
            _encoding = encoding;
            Editor.Text = text;
            _savedText = Editor.Text;
            FilePath = path;
            Title = Path.GetFileName(path);
            OnDisk(path);
            Changed?.Invoke();
        }

        private byte[] _onDisk;

        /// <summary>The file as it is at <paramref name="path"/> now is what this tab holds.</summary>
        private void OnDisk(string path)
        {
            _onDisk = Stamp(path);
            Editor.PlainText = _state.IsAppFile(path);
        }

        /// <summary>
        /// A digest of the file's bytes; null when there is no file to read. By content, not by time: two writes
        /// can fall within one tick of the file system's clock.
        /// </summary>
        private static byte[] Stamp(string path)
        {
            try
            {
                return File.Exists(path) ? System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)) : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// The file was written by something else since this tab loaded or saved it: saving from here would replace
        /// that. A file that is gone, or can't be read, is not a change to ask about.
        /// </summary>
        public bool ChangedOnDisk => FilePath != null && _onDisk != null && Stamp(FilePath) is byte[] now && !now.AsSpan().SequenceEqual(_onDisk);

        public void Save(string path)
        {
            SqlSense.Data.Connections.TextFile.Write(path, Editor.Text, _encoding);
            _savedText = Editor.Text;
            FilePath = path;
            Title = Path.GetFileName(path);
            OnDisk(path);
            Changed?.Invoke();
        }

        // ------------------------------------------------------------------ run

        public void ShowResults(bool show)
        {
            if (_results.IsVisible == show) return;
            if (!show) RememberSplit();
            _results.IsVisible = show;
            Children[1].IsVisible = show;
            // Results take the share of the height they were last dragged to, in any query (half at first).
            var share = _state.Ui.ResultsShare ?? 0.5;
            RowDefinitions[0].Height = new GridLength(show ? 1 - share : 1, GridUnitType.Star);
            RowDefinitions[2].Height = show ? new GridLength(share, GridUnitType.Star) : new GridLength(0);
        }

        /// <summary>Keeps the share of the height the results have now, for the next query and the next session.</summary>
        internal void RememberSplit()
        {
            var editor = RowDefinitions[0].ActualHeight;
            var results = RowDefinitions[2].ActualHeight;
            if (_results.IsVisible && editor > 0 && results > 0) _state.Ui.ResultsShare = results / (editor + results);
        }

        public bool ResultsVisible => _results.IsVisible;

        /// <summary>Runs the selection, or the whole script when nothing is selected.</summary>
        public async Task RunAsync()
        {
            if (IsRunning) return;
            if (Editor.PlainText)
            {
                Status?.Invoke("This is one of SqlSense Studio's own files, not a script: it is not sent to a server.");
                return;
            }
            var script = Editor.SelectedOrAllText;
            if (string.IsNullOrWhiteSpace(script)) return;
            if (_session.Info == null)
            {
                Status?.Invoke("Choose a connection first (Connections…).");
                return;
            }
            IsRunning = true;
            RememberResultsSource();
            _results.Clear();
            _results.Script = script;
            ShowResults(true);
            Changed?.Invoke();
            Status?.Invoke("Running…");

            var maxRows = _state.MaxRows;
            QueryOutcome outcome;
            try
            {
                outcome = await Task.Run(() => _session.Run(script, maxRows,
                    set => Dispatcher.UIThread.Post(() => _results.AddResult(set)),
                    (message, isError) => Dispatcher.UIThread.Post(() => _results.AddMessage(message))));

                // Posted after the result callbacks above, so the counts below see every result set.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (_results.ResultSets == 0 || outcome.Failed) _results.ShowMessages();
                var state = outcome.Cancelled ? "Cancelled" : outcome.Failed ? "Finished with errors" : "Done";
                _results.AddMessage($"{state} in {outcome.Elapsed.TotalSeconds:0.00} s");
                Status?.Invoke($"{state} · {outcome.Rows:N0} row{(outcome.Rows == 1 ? "" : "s")} · {outcome.Elapsed.TotalSeconds:0.00} s");
            }
            catch (Exception ex)
            {
                Log.Error("Running a query", ex);
                _results.AddMessage(ex.GetType().Name + ": " + ex.Message);
                _results.ShowMessages();
                Status?.Invoke("Finished with errors");
                return;
            }
            finally
            {
                // Whatever happened, the tab must not stay "running": Run, the connection lists and closing depend on it.
                IsRunning = false;
                Changed?.Invoke();
            }

            // Objects created or changed by the script show up in suggestions without a manual refresh.
            try
            {
                var info = _session.Info;
                if (!outcome.Failed && info != null && SqlSenseSettings.Current.RefreshAfterDdl)
                    foreach (var database in DdlDetector.ChangedDatabases(script, _session.Database))
                        SchemaService.Refresh(info, database);
            }
            catch (Exception ex)
            {
                Log.Error("Refresh after DDL", ex);
            }
        }

        public void Cancel()
        {
            if (!IsRunning) return;
            Status?.Invoke("Cancelling…");
            _session.Cancel();
        }

        public void RefreshSuggestions()
        {
            var info = _session.Info;
            SqlSense.Data.Connections.SecretStore.Invalidate();
            if (info != null) SchemaService.Refresh(info, _session.Database);
        }

        public void Dispose()
        {
            _session.Cancel();
            _session.Dispose();
        }
    }
}
