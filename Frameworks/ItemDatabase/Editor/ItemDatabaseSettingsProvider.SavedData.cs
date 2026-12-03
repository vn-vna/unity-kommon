using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.ItemDatabase.Editor
{
    internal sealed partial class ItemDatabaseSettingsProvider
    {
        private const int SavedDataPageSize = 20;
        private static readonly string[] SavedDataSources =
            { "Choose a source", "Tool-owned fixture", "Offline copy (read-only)", "Live player save (not admitted)" };
        private int _savedDataSource;
        private int _savedDataAmount = 1;
        private int _savedDataPage;
        private bool _savedDataHasDraft;
        private string _savedDataStatus;
        private MessageType _savedDataMessageType;
        private SavedItemDebugSession.Snapshot _savedDataSnapshot;
        private SavedItemDebugSession.Preview _savedDataPreview;
        private Task<SavedItemDebugSession.Preview> _savedDataPending;
        private SavedItemDebugSession.Snapshot _savedDataPendingSource;
        private bool _savedDataAcceptPending;
        private bool _savedDataWatchingPlay;

        partial void DeactivateSavedDataDebugger()
        {
            if (_savedDataWatchingPlay)
            {
                EditorApplication.playModeStateChanged -= SavedDataPlayChanged;
                _savedDataWatchingPlay = false;
            }
            ClearSavedDataContext();
        }

        private void SavedDataPlayChanged(PlayModeStateChange state)
        {
            // This handler stays registered while another settings tab is drawn.
            ClearSavedDataContext();
            if (state == PlayModeStateChange.EnteredEditMode) Repaint();
        }

        private void ClearSavedDataContext()
        {
            _savedDataSource = 0;
            _savedDataSnapshot = null;
            _savedDataPreview = null;
            _savedDataHasDraft = false;
            _savedDataStatus = null;
            _savedDataPage = 0;
            _savedDataAmount = 1;
            _savedDataAcceptPending = false;
        }

        private void SavedDataStatus(string message, MessageType type = MessageType.Info)
        {
            _savedDataStatus = message;
            _savedDataMessageType = type;
        }

        private static async Task<SavedItemDebugSession.Preview> CreateSavedDataFixture(SavedItemDebugSession session)
        {
            await session.CreateFixtureAsync();
            return null;
        }

        private void StartSavedDataPending(Task<SavedItemDebugSession.Preview> task)
        {
            _savedDataPending = task;
            EditorApplication.update += RepaintSavedDataPending;
        }

        private void RepaintSavedDataPending()
        {
            if (_savedDataPending == null || _savedDataPending.IsCompleted)
            {
                EditorApplication.update -= RepaintSavedDataPending;
                if (_savedDataAcceptPending) Repaint();
                else DrainSavedDataPending();
            }
        }

        private void DrainSavedDataPending()
        {
            if (_savedDataPending == null || !_savedDataPending.IsCompleted) return;
            try
            {
                var preview = _savedDataPending.GetAwaiter().GetResult();
                if (!_savedDataAcceptPending) return;
                if (preview == null)
                    SavedDataStatus("Fixture created and verified. Select Read to inspect it.");
                else if (ReferenceEquals(_savedDataPendingSource, _savedDataSnapshot))
                {
                    _savedDataPreview = preview;
                    SavedDataStatus("Preview ready. Nothing has been written to the fixture.");
                }
            }
            catch (Exception error)
            {
                if (_savedDataAcceptPending) SavedDataStatus(error.Message, MessageType.Error);
            }
            finally
            {
                _savedDataPending = null;
                _savedDataPendingSource = null;
                _savedDataAcceptPending = false;
            }
        }

        partial void DrawSavedDataDebugger()
        {
            if (!_savedDataWatchingPlay)
            {
                EditorApplication.playModeStateChanged += SavedDataPlayChanged;
                _savedDataWatchingPlay = true;
            }
            if (Event.current.type == EventType.Layout) DrainSavedDataPending();
            EditorGUILayout.LabelField("Saved Item Data", EditorStyles.boldLabel);
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                ClearSavedDataContext();
                EditorGUILayout.HelpBox("Saved Item Data is available in Edit Mode only.", MessageType.Info);
                return;
            }

            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape
                && (_savedDataHasDraft || _savedDataPreview != null || _savedDataPendingSource != null))
            {
                _savedDataAcceptPending = false;
                _savedDataPreview = null;
                _savedDataHasDraft = false;
                _savedDataAmount = 1;
                SavedDataStatus("Draft cancelled.");
                Event.current.Use();
            }

            using (new EditorGUI.DisabledScope(_savedDataPending != null))
            {
                int selected = EditorGUILayout.Popup("Source", _savedDataSource, SavedDataSources);
                if (selected != _savedDataSource)
                {
                    ClearSavedDataContext();
                    _savedDataSource = selected;
                }
            }
            if (_savedDataPending != null)
            {
                EditorGUILayout.HelpBox("Preparing the fixture operation…", MessageType.Info);
                return;
            }
            if (_savedDataSource == 0) return;
            if (_savedDataSource == 3)
            {
                EditorGUILayout.HelpBox("The live adapter has no exclusive debugger authority. No player files or preferences are read or written.", MessageType.Info);
                return;
            }

            var files = new SavedItemDebugFiles(Path.Combine(Application.dataPath, "..", "Library", "ItemDatabaseSavedDebug"));
            var session = new SavedItemDebugSession(files);
            bool fixture = _savedDataSource == 1;
            EditorGUILayout.HelpBox(fixture
                ? "The fixture has its own store ID and one synthetic ordinary stack. It uses the real item commit format but is never opened by the game."
                : "Place offline copies of item_db.commit.0.dat through item_db.commit.2.dat in the folder below. No live storage is discovered. Copies are never written.",
                MessageType.Info);
            EditorGUILayout.SelectableLabel(fixture ? files.Root : files.Import, EditorStyles.textField,
                GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (fixture && _savedDataSnapshot == null && GUILayout.Button("Create isolated fixture…")
                && EditorUtility.DisplayDialog("Create isolated fixture?",
                    "Create one synthetic ordinary stack in the project debug folder. Existing fixtures are never overwritten.",
                    "Create fixture", "Cancel")
                && _savedDataSource == 1 && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                _savedDataAcceptPending = true;
                StartSavedDataPending(CreateSavedDataFixture(session));
            }
            if (_savedDataPending != null) return;

            if (GUILayout.Button(_savedDataSnapshot == null ? "Read" : "Reload (discard draft)"))
            {
                _savedDataSnapshot = null;
                _savedDataPreview = null;
                _savedDataHasDraft = false;
                _savedDataAmount = 1;
                _savedDataPage = 0;
                try
                {
                    _savedDataSnapshot = session.Read(fixture);
                    SavedDataStatus(_savedDataSnapshot.Notes ?? "Snapshot read and checked.");
                }
                catch (Exception error) { SavedDataStatus(error.Message, MessageType.Error); }
            }
            if (_savedDataSnapshot != null)
                DrawSavedDataSnapshot(session);
            if (_savedDataStatus != null)
                EditorGUILayout.HelpBox(_savedDataStatus, _savedDataMessageType);
        }

        private void DrawSavedDataSnapshot(SavedItemDebugSession session)
        {
            var doc = _savedDataSnapshot.Document;
            EditorGUILayout.LabelField("Store ID", doc.storeId);
            EditorGUILayout.LabelField("Revision", doc.state.revision.ToString());
            EditorGUILayout.LabelField("Stacks / quarantine / receipts",
                $"{doc.state.items.Count} / {doc.state.quarantine.Count} / {doc.receipts.Count}");
            int size = doc.state.items.Count;
            int pageCount = Math.Max(1, (size + SavedDataPageSize - 1) / SavedDataPageSize);
            if (pageCount > 1)
                _savedDataPage = Mathf.Clamp(EditorGUILayout.IntField($"Page (1–{pageCount})", _savedDataPage + 1),
                    1, pageCount) - 1;
            int first = _savedDataPage * SavedDataPageSize;
            for (int i = first; i < Math.Min(size, first + SavedDataPageSize); i++)
            {
                var item = doc.state.items[i];
                EditorGUILayout.LabelField(item.itemId ?? "(missing ID)");
                EditorGUILayout.SelectableLabel(item.key ?? "(missing key)", EditorStyles.textField,
                    GUILayout.Height(EditorGUIUtility.singleLineHeight));
            }
            if (!_savedDataSnapshot.IsFixture) return;

            EditorGUILayout.LabelField("Recorded stack quantity", SavedItemDebugSession.FixtureQuantity(_savedDataSnapshot));
            int amount = EditorGUILayout.IntField("Decrease quantity by", _savedDataAmount);
            if (amount != _savedDataAmount)
            {
                _savedDataAmount = amount;
                _savedDataHasDraft = true;
                _savedDataPreview = null;
                SavedDataStatus("Dirty draft; preview required.");
            }
            using (new EditorGUI.DisabledScope(amount < 1))
                if (GUILayout.Button("Preview decrease"))
                {
                    _savedDataPreview = null;
                    _savedDataHasDraft = true;
                    _savedDataAcceptPending = true;
                    _savedDataPendingSource = _savedDataSnapshot;
                    StartSavedDataPending(session.PreviewAsync(_savedDataSnapshot, amount));
                }
            var preview = _savedDataPreview;
            if (preview == null) return;
            string details = $"{preview.Delta.Key}\nQuantity: {preview.Delta.PreviousQuantity} → {preview.Delta.CurrentQuantity}\n"
                + $"Revision: {preview.Context.ExpectedRevision} → {preview.Context.ExpectedRevision + 1}";
            EditorGUILayout.HelpBox(details, MessageType.Info);
            if (GUILayout.Button("Apply to fixture…")
                && EditorUtility.DisplayDialog("Apply saved item change?", details + "\n\nWrite to this isolated fixture only?",
                    "Apply to fixture", "Cancel")
                && ReferenceEquals(_savedDataPreview, preview)
                && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                _savedDataPreview = null;
                _savedDataSnapshot = null;
                _savedDataHasDraft = false;
                try
                {
                    session.Apply(preview);
                    SavedDataStatus($"Commit acknowledged. Operation {preview.Context.OperationId}. Read to inspect the durable result.");
                }
                catch (Exception error) { SavedDataStatus(error.Message, MessageType.Error); }
            }
        }
    }
}
