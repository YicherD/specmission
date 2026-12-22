using SpecMission.UI.Localization;
using Xunit;

namespace SpecMission.Tests
{
    public class LocalizationTests
    {
        // 由源码中 CoreText.T("...") 的所有 key 生成（Core + UI 两层的会话/状态提示）。
        private static readonly string[] BridgedKeys =
        {
            "core.approvalRoundsLimit", "core.askUser", "core.bgCompleted", "core.bgStarted",
            "core.cmdNotFoundHint", "core.compactAfter", "core.compactBefore", "core.compactDone",
            "core.compactFailed", "core.compactNoGain", "core.compactNoSession", "core.compactNotNeeded",
            "core.loopTextRepeat", "core.loopToolRepeat", "core.permApproved", "core.permAutoApproved",
            "core.permDenied", "core.permRejected", "core.reasonCdOutside", "core.reasonCdSystem",
            "core.reasonCmdDynamic", "core.reasonCmdInMission", "core.reasonCmdOutside", "core.reasonCredential",
            "core.reasonDynamicPath", "core.reasonEnvOp", "core.reasonEval", "core.reasonInMission",
            "core.reasonInternalTool", "core.reasonNetwork", "core.reasonNoPath", "core.reasonOutsideMission",
            "core.reasonSystemDenied", "core.reasonSystemOp", "core.reasonUnknownTool", "core.rollbackTo",
            "core.snapshotSerializeFailed", "core.you",
            "ui.acpAgentRequest", "ui.acpNoImage", "ui.acpStartFailed", "ui.approvalRequest",
            "ui.cancel", "ui.clipboardNoFiles", "ui.commandFailed", "ui.conditionalMarker", "ui.confirm",
            "ui.continue", "ui.continueTask", "ui.delete", "ui.deleteConfirm", "ui.deleteDirHint",
            "ui.errorPrefix", "ui.fileMissing", "ui.invalidPath", "ui.listMarker", "ui.loopAsk",
            "ui.loopPaused", "ui.newFile", "ui.newFolder", "ui.openedExisting", "ui.pasteIntoSelf",
            "ui.pasteNameConflict", "ui.pasteSourceMissing", "ui.pasteTargetInvalid", "ui.queued",
            "ui.queuedCancelled", "ui.queuedPriority", "ui.recoveryHint", "ui.restoreDone",
            "ui.restoreDoneEvent", "ui.restoredQueued", "ui.savedOversized", "ui.sendNowMarked",
            "ui.snapshotBeforeRollback", "ui.snapshotCreated", "ui.stop", "ui.stopRequested",
            "ui.agentModeTip", "ui.closeWindowTip", "ui.maximizeTip", "ui.minimizeTip",
            "ui.providerModelTip", "ui.recentTip", "ui.restoreTip", "ui.thinkingTip",
            "ui.switch", "ui.switchSessionConfirm", "ui.tipLine", "ui.truncatedMarker",
            "ui.xamlOversized", "ui.xamlParseFailed"
        };

        [Fact]
        public void BridgedKeysResolveInBothLanguages()
        {
            // 桥接 key 在 en/zh 两套字典里都必须能解析，否则界面上会退化成 "ui.xxx" 原文。
            try
            {
                foreach (var lang in new[] { "en", "zh" })
                {
                    UiText.Instance.SetLanguage(lang);
                    foreach (var key in BridgedKeys)
                        Assert.NotEqual(key, UiText.Instance.GetForCore(key));
                }
            }
            finally
            {
                UiText.Instance.SetLanguage("en");
            }
        }
    }
}
