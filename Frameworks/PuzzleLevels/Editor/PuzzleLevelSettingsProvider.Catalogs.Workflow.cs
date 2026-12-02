using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Com.Scheherazade.Common.Editor.Toolkit;
using Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor.Catalogs;
using UnityEditor;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.PuzzleLevels.Editor
{
    public partial class PuzzleLevelSettingsProvider
    {
        private MessageType _catalogStatusType = MessageType.Info;
        private string _catalogOperationLabel;
        private string _catalogPublishingId;
        private string _catalogChangeJson;
        private string _catalogChangeBase;
        private HashSet<string> _catalogChangedIds = new HashSet<string>(StringComparer.Ordinal);
        private CatalogCollectionPlan _catalogIssuesPlan;
        private string _catalogIssuesJson;
        private IReadOnlyList<CatalogSettingsIssue> _catalogIssues = Array.Empty<CatalogSettingsIssue>();
        private int _catalogIssuePage;
        private int _catalogReceiptPage;
        private int _catalogTracePage;
        private bool _catalogReceiptExpanded;
        private static bool CatalogVietnamese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "vi";
        private static string CatalogDisplayName(string value) => CatalogSettingsPresentation.DisplayName(value, CatalogVietnamese);

        private void UpdateCatalogPresentation(string json)
        {
            if (_catalogChangeJson != json || _catalogChangeBase != CatalogSettingsDraftStore.Base)
            {
                _catalogChangedIds = CatalogSettingsPresentation.ChangedCatalogIds(CatalogSettingsDraftStore.Draft.catalogs, CatalogSettingsDraftStore.Base);
                _catalogChangeJson = json;
                _catalogChangeBase = CatalogSettingsDraftStore.Base;
            }
            if (_catalogIssuesPlan == _catalogPlan && _catalogIssuesJson == json) return;
            if (_catalogIssuesPlan != _catalogPlan) _catalogIssuePage = 0;
            _catalogIssues = CatalogSettingsPresentation.Issues(_catalogPlan, CatalogSettingsDraftStore.Draft.catalogs);
            _catalogIssuesPlan = _catalogPlan;
            _catalogIssuesJson = json;
        }

        private bool CanLeaveCatalogContext()
        {
            if (CatalogSettingsPresentation.CanSwitchContext(CatalogBusy, _catalogPublishingId != null)) return true;
            _catalogStatus = Text("Publication is still active. Cancel and wait for its receipt before switching catalogs or settings tabs.",
                "Xuất bản vẫn đang chạy. Hủy và chờ biên nhận trước khi đổi catalog hoặc tab cài đặt.");
            _catalogStatusType = MessageType.Warning;
            Repaint();
            return false;
        }

        private void ShowCatalogResults(bool issues = false)
        {
            NavigateCatalogSection(CatalogSettingsSection.Preview);
            CatalogNavigation.ResultsTab = issues ? 4 : 0;
            if (!issues) _catalogPreviewTab = 0;
            CatalogNavigation.ResultsScroll = Vector2.zero;
        }

        private void DrawCatalogCollectionFeedback()
        {
            EditorGUILayout.LabelField(Text("All catalogs · ", "Toàn bộ catalog · ")
                + (CatalogDirty ? Text("Unapplied changes", "Có thay đổi chưa áp dụng") : Text("Configuration applied", "Cấu hình đã áp dụng")), EditorStyles.miniBoldLabel);
            if (CatalogBusy)
            {
                string state = _catalogCancellation != null && _catalogCancellation.IsCancellationRequested
                    ? Text("Cancellation requested. Waiting for the operation to finish; accepted writes may remain.", "Đã yêu cầu hủy. Chờ tác vụ kết thúc; dữ liệu đã ghi có thể còn.")
                    : _catalogOperationLabel;
                EditorGUILayout.HelpBox(state, MessageType.Info);
            }
            else if (!string.IsNullOrEmpty(_catalogStatus))
            {
                EditorGUILayout.HelpBox(_catalogStatus, _catalogStatusType);
            }
            if (_catalogPlan == null) return;
            if (!CatalogPlanCurrent)
            {
                EditorGUILayout.LabelField(Text("Prepared results are stale · prepare again before publication.", "Kết quả đã cũ · chuẩn bị lại trước khi xuất bản."), EditorStyles.wordWrappedMiniLabel);
            }
            using (new EditorGUI.DisabledScope(CatalogBusy))
            {
                string label = _catalogIssues.Count > 0
                    ? Text("Show issues", "Xem lỗi") + " (" + _catalogIssues.Count + ")"
                    : Text("View prepared results", "Xem kết quả đã chuẩn bị");
                if (GUILayout.Button(label, EditorStyles.miniButton, GUILayout.ExpandWidth(false))) ShowCatalogResults(_catalogIssues.Count > 0);
            }
        }

        private void DrawCatalogIssues()
        {
            if (_catalogIssues.Count == 0) return;
            EditorGUILayout.LabelField(Text("Collection issues", "Lỗi toàn bộ catalog") + " · " + _catalogIssues.Count, EditorStyles.boldLabel);
            _catalogIssuePage = Mathf.Clamp(_catalogIssuePage, 0, CatalogSettingsPresentation.PageCount(_catalogIssues.Count) - 1);
            DrawCatalogPager(ref _catalogIssuePage, _catalogIssues.Count, CatalogSettingsPresentation.IssuesPerPage);
            foreach (CatalogSettingsIssue issue in _catalogIssues.Skip(_catalogIssuePage * CatalogSettingsPresentation.IssuesPerPage).Take(CatalogSettingsPresentation.IssuesPerPage))
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField(issue.CatalogName, EditorStyles.miniBoldLabel);
                    EditorGUILayout.HelpBox(issue.Message, MessageType.Error);
                    if (issue.CatalogId == _catalogSelection) continue;
                    if (GUILayout.Button(Text("Review this catalog", "Kiểm tra catalog này"), EditorStyles.miniButton))
                    {
                        NavigateCatalog(issue.CatalogId);
                        NavigateCatalogSection(CatalogSettingsSection.Preview);
                        CatalogNavigation.ResultsTab = 4;
                        CatalogNavigation.ResultsScroll = Vector2.zero;
                        GUIUtility.ExitGUI();
                    }
                }
            }
            GUILayout.Space(6);
        }

        private static void DrawCatalogPager(ref int page, int count, int pageSize)
        {
            int pages = CatalogSettingsPresentation.PageCount(count, pageSize);
            page = Mathf.Clamp(page, 0, pages - 1);
            if (pages <= 1) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(page == 0))
                {
                    if (GUILayout.Button(Text("Previous", "Trước"), EditorStyles.miniButton)) page--;
                }
                GUILayout.Label((page + 1) + " / " + pages, EditorStyles.centeredGreyMiniLabel);
                using (new EditorGUI.DisabledScope(page == pages - 1))
                {
                    if (GUILayout.Button(Text("Next", "Sau"), EditorStyles.miniButton)) page++;
                }
            }
        }

        private void DrawCatalogSnapshotSummary(PuzzleLevelCatalog catalog)
        {
            using (new EditorGUILayout.VerticalScope(EditorGuiStyles.Card))
            {
                EditorGuiLayout.DrawSectionHeader(Text("Prepared snapshot", "Bản chuẩn bị"));
                CatalogPlan plan = _catalogPlan?.Catalogs.FirstOrDefault(item => item.Id == catalog.id);
                if (plan == null)
                {
                    EditorGUILayout.LabelField(Text("Not prepared. Preview All prepares the collection without publishing.", "Chưa chuẩn bị. Xem trước tất cả chuẩn bị danh sách mà không xuất bản."), EditorStyles.wordWrappedLabel);
                    return;
                }
                if (!CatalogPlanCurrent) EditorGUILayout.HelpBox(Text("Stale snapshot · prepare again for current results.", "Bản chuẩn bị đã cũ · chuẩn bị lại để có kết quả hiện tại."), MessageType.Warning);
                EditorGUILayout.LabelField(Text("Validation", "Kiểm tra"), plan.Errors.Count == 0 ? Text("No issues in this snapshot", "Không có lỗi trong bản này") : plan.Errors.Count + Text(" issues", " lỗi"));
                EditorGUILayout.LabelField(Text("Collected files", "Tệp đã thu thập"), plan.Inputs.Count.ToString());
                EditorGUILayout.LabelField(Text("Processed artifacts", "Dữ liệu đã xử lý"), plan.Artifacts.Count.ToString());
                EditorGUILayout.LabelField(Text("Package files", "Tệp trong gói"), plan.Outputs.Count.ToString());
                EditorGUILayout.LabelField(Text("Build-only deliveries", "Tệp chỉ giao khi build"), plan.Deliveries.Count(item => item.Trigger == CatalogPublishTrigger.PlayerBuild).ToString());
                EditorGUILayout.LabelField(Text("Manual deliveries", "Tệp xuất thủ công"), plan.Deliveries.Count(item => item.Trigger == CatalogPublishTrigger.Manual).ToString());
                EditorGUILayout.LabelField(Text("Planned transfer bytes", "Byte dự kiến giao"), plan.Deliveries.Sum(item => item.Artifact.Size).ToString("N0", CultureInfo.CurrentCulture) + " B");
            }
        }

        private CatalogPublicationAvailability CatalogPublicationState => CatalogSettingsPresentation.PublicationAvailability(
            _catalogPlan, _catalogSelection, CatalogBusy, EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling,
            JsonUtility.ToJson(PuzzleLevelCatalogSettings.instance) != CatalogSettingsDraftStore.Base, CatalogPlanCurrent, CatalogDirty);

        private string CatalogPublicationReason(CatalogPublicationAvailability availability)
        {
            switch (availability)
            {
                case CatalogPublicationAvailability.Ready: return Text("Ready to publish this catalog's prepared manual deliveries.", "Sẵn sàng xuất thủ công các tệp đã chuẩn bị của catalog này.");
                case CatalogPublicationAvailability.Busy: return Text("Wait for the active operation or cancel it. Accepted writes cannot be undone.", "Chờ tác vụ hiện tại hoặc hủy. Không thể hoàn tác dữ liệu đã ghi.");
                case CatalogPublicationAvailability.EditorUnavailable: return Text("Publication requires Edit Mode after compilation finishes.", "Xuất bản cần chế độ Edit sau khi biên dịch xong.");
                case CatalogPublicationAvailability.Conflict: return Text("Saved settings changed externally. Revert All Changes and review before applying/publishing.", "Cấu hình đã lưu thay đổi bên ngoài. Khôi phục mọi thay đổi và kiểm tra trước khi áp dụng/xuất bản.");
                case CatalogPublicationAvailability.NotPrepared: return Text("Use Preview All to prepare exact files and destinations first.", "Dùng Xem trước tất cả để chuẩn bị tệp và đích chính xác trước.");
                case CatalogPublicationAvailability.Stale: return Text("The preview is stale. Preview All again; use Apply All to save changed configuration.", "Bản xem trước đã cũ. Xem trước lại; dùng Áp dụng tất cả để lưu cấu hình đã đổi.");
                case CatalogPublicationAvailability.Invalid: return Text("Resolve the collection issues, then Preview All again.", "Sửa lỗi toàn bộ catalog rồi Xem trước tất cả lại.");
                case CatalogPublicationAvailability.Unapplied: return Text("Apply All to save the reviewed collection configuration before publication.", "Áp dụng tất cả để lưu cấu hình danh sách đã kiểm tra trước khi xuất bản.");
                case CatalogPublicationAvailability.NoSelection: return Text("Select a catalog present in this prepared snapshot.", "Chọn catalog có trong bản chuẩn bị này.");
                case CatalogPublicationAvailability.BuildOnly: return Text("Build-only delivery · these files are scheduled when preparing a player build. There is no manual Publish action; inclusion is not observed here.", "Chỉ khi build · các tệp được giao khi chuẩn bị bản build. Không có thao tác xuất thủ công; tại đây không xác nhận kết quả build.");
                default: return Text("No manual deliveries in this snapshot. The catalog may be disabled, empty, or have no manual uploader.", "Bản này không có tệp xuất thủ công. Catalog có thể đã tắt, rỗng hoặc không có plugin xuất thủ công.");
            }
        }

        private void DrawCatalogReceipt()
        {
            if (!_catalogReceipts.TryGetValue(_catalogSelection, out CatalogPublishReceipt receipt)) return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(Text("Publication receipt · selected catalog", "Biên nhận xuất bản · catalog đang chọn"), EditorStyles.miniBoldLabel);
                var completed = receipt.Completed;
                MessageType type = !string.IsNullOrEmpty(receipt.Error) ? MessageType.Error : receipt.Status.StartsWith("Cancelled", StringComparison.Ordinal) ? MessageType.Warning : MessageType.Info;
                EditorGUILayout.HelpBox(CatalogDisplayName(receipt.Status) + " · " + completed.Count + Text(" accepted writes", " lần ghi được chấp nhận") + (string.IsNullOrEmpty(receipt.Error) ? "" : "\n" + receipt.Error), type);
                CatalogPlan plan = _catalogPlan?.Catalogs.FirstOrDefault(item => item.Id == _catalogSelection);
                if (plan == null || !CatalogPlanCurrent || receipt.PlanHash != CatalogPipeline.DeliveryHash(plan))
                {
                    EditorGUILayout.LabelField(Text("Receipt belongs to an older plan; accepted writes remain recorded here.", "Biên nhận thuộc kế hoạch cũ; dữ liệu đã ghi vẫn được ghi nhận tại đây."), EditorStyles.wordWrappedMiniLabel);
                }
                _catalogReceiptExpanded = EditorGUILayout.Foldout(_catalogReceiptExpanded, Text("Accepted write details", "Chi tiết dữ liệu đã ghi"), true);
                if (!_catalogReceiptExpanded) return;
                _catalogReceiptPage = Mathf.Clamp(_catalogReceiptPage, 0, CatalogSettingsPresentation.PageCount(completed.Count, 10) - 1);
                foreach (string entry in completed.Skip(_catalogReceiptPage * 10).Take(10)) EditorGUILayout.LabelField(entry, EditorStyles.wordWrappedMiniLabel);
                DrawCatalogPager(ref _catalogReceiptPage, completed.Count, 10);
            }
        }
    }
}
