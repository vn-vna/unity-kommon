using Com.Scheherazade.Common.Integration;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Integration
{
    internal sealed class ThirdPartyManagerSettingsProvider : SettingsProvider
    {
        private FirebaseCoreEditorStatus? _lastDrawn;

        private ThirdPartyManagerSettingsProvider() : base(
            "Project/Integration/Third Party Manager", SettingsScope.Project,
            new[] { "Firebase", "Core", "startup", "Tracking", "Remote Config", "Segmentation", "consent", "retry" })
        { }

        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider() => new ThirdPartyManagerSettingsProvider();

        public override void OnGUI(string searchContext)
        {
            var status = IntegrationCentre.InspectFirebaseCore();
            _lastDrawn = status;
            EditorGUILayout.LabelField("Firebase Core", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(Describe(status), MessageType.None);
            EditorGUILayout.LabelField(
                "Core starts on the first provider request. Providers share that attempt and reuse a successful result for the session. Core readiness does not mean Analytics is ready or Remote Config has fetched values.",
                EditorStyles.wordWrappedLabel);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Provider settings", EditorStyles.boldLabel);
            OpenSettingsButton("Tracking");
            OpenSettingsButton("Remote Config");
            OpenSettingsButton("User Segmentation");
            EditorGUILayout.LabelField(
                "Tracking consent also governs Segmentation’s Analytics writes. Revoked updates are not replayed. Remote Config does not require tracking consent.",
                EditorStyles.wordWrappedLabel);
        }

        public override void OnInspectorUpdate()
        {
            if (_lastDrawn != IntegrationCentre.InspectFirebaseCore()) Repaint();
        }

        private static void OpenSettingsButton(string section)
        {
            if (GUILayout.Button(section))
                SettingsService.OpenProjectSettings("Project/Integration/" + section);
        }

        private static string Describe(FirebaseCoreEditorStatus status) => status switch
        {
            FirebaseCoreEditorStatus.OutsidePlayMode => "Edit Mode · Enter Play Mode to see session status.",
            FirebaseCoreEditorStatus.NoActiveCentre => "Play Mode · No active Integration Centre.",
            FirebaseCoreEditorStatus.NotRequested => "Not requested · Waiting for a provider.",
            FirebaseCoreEditorStatus.Starting => "Starting · A Core request is in progress.",
            FirebaseCoreEditorStatus.Ready => "Ready · Firebase Core is available for this session.",
            FirebaseCoreEditorStatus.FailedCanRetry => "Failed · The next provider request can retry once.",
            FirebaseCoreEditorStatus.FailedFinal => "Failed · No retries remain in this session. Check the provider log in the Console.",
            FirebaseCoreEditorStatus.SessionClosed => "Session closed · No active Core request.",
            _ => "Status unavailable."
        };
    }
}
