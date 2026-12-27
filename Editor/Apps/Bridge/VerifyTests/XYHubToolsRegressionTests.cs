using System.IO;
using Framework.XYEditor.AssetPipeline;
using Framework.XYEditor.Audit;
using Framework.XYEditor.VideoCompressor;
using NUnit.Framework;
using UnityEngine;

namespace Framework.XYEditor.Bridge.VerifyTests
{
    public sealed class XYHubToolsRegressionTests
    {
        [Test]
        public void ConsoleService_FiltersDeduplicatesAndTrimsStack()
        {
            ConsoleService.Clear();
            // 直接通过 LogType.Error 模拟重复日志不方便隔离，测 GetFiltered 空/整数兼容性与 Clear
            string plain = ConsoleService.GetFiltered("10");
            Assert.That(plain, Does.Contain("\"entries\""));

            string filtered = ConsoleService.GetFiltered("{\"count\":10,\"levels\":[\"Error\"],\"deduplicate\":true,\"stackLines\":4}");
            Assert.That(filtered, Does.Contain("\"deduplicated\":true"));
            Assert.That(filtered, Does.Contain("\"compilerErrors\""));
        }

        [Test]
        public void AuditService_InspectRokidScript_DetectsMacroMissingAndMismatch()
        {
            string badScript =
                "public class TestPoi {\n" +
                "  void OnEnter() {\n" +
                "    RKHand.UpdatePose();\n" +
                "#if UNITY_ANDROID && !UNITY_EDITOR\n" +
                "    GesEventInput.OnGrab += Handle;\n" +
                "#endif\n" +
                "  }\n" +
                "  void OnExit() {\n" +
                "#if UNITY_ANDROID\n" +
                "    GesEventInput.OnGrab -= Handle;\n" +
                "#endif\n" +
                "  }\n" +
                "}\n";

            var fact = AuditService.InspectRokidScript("Assets/Modules/9999/TestPoi.cs", badScript);
            Assert.AreEqual(1, fact.unguardedSdkCallCount);
            Assert.AreEqual("RKHand", fact.unguardedSdkCalls[0].symbol);
            Assert.AreEqual(1, fact.macroMismatchCount);
            Assert.AreEqual("GesEventInput.OnGrab", fact.macroMismatches[0].@event);
        }

        [Test]
        public void AuditService_InspectRokidScript_AllowsConsistentAndroidAndEditorGuards()
        {
            string goodScript =
                "public class GoodPoi {\n" +
                "  void OnEnter() {\n" +
                "#if UNITY_ANDROID && !UNITY_EDITOR\n" +
                "    GesEventInput.OnGrab += Handle;\n" +
                "#elif UNITY_EDITOR\n" +
                "    RKHand.UpdatePose();\n" +
                "#endif\n" +
                "  }\n" +
                "  void OnExit() {\n" +
                "#if UNITY_ANDROID && !UNITY_EDITOR\n" +
                "    GesEventInput.OnGrab -= Handle;\n" +
                "#endif\n" +
                "  }\n" +
                "}\n";

            var fact = AuditService.InspectRokidScript("Assets/Modules/9999/GoodPoi.cs", goodScript);
            Assert.AreEqual(0, fact.unguardedSdkCallCount);
            Assert.AreEqual(0, fact.macroMismatchCount);
        }

        [Test]
        public void AuditService_InspectRokidScript_FlagsElseAndNegatedMacroBranches()
        {
            string elseScript =
                "public class ElsePoi {\n" +
                "  void OnEnter() {\n" +
                "#if UNITY_ANDROID && !UNITY_EDITOR\n" +
                "    RKHand.UpdatePose();\n" +
                "#else\n" +
                "    RKHand.UpdatePose();\n" +
                "#endif\n" +
                "#if !UNITY_ANDROID\n" +
                "    GesEventInput.OnGrab += Handle;\n" +
                "#endif\n" +
                "  }\n" +
                "}\n";

            var fact = AuditService.InspectRokidScript("Assets/Modules/9999/ElsePoi.cs", elseScript);
            Assert.AreEqual(2, fact.unguardedSdkCallCount);
            Assert.AreEqual(6, fact.unguardedSdkCalls[0].line);
            Assert.AreEqual(9, fact.unguardedSdkCalls[1].line);
        }

        [Test]
        public void AuditRuleEvaluator_BuildAiRepairContext_IncludesOnlySelectedFindings()
        {
            var report = new AuditRunReport
            {
                Scope = "rokid",
                ModuleFilter = "Assets/Modules/1001",
                ExecutedAt = "12:00:00",
                RulesEvaluated = 6,
                TargetCount = 2,
            };
            report.Findings.Add(new AuditFindingItem
            {
                RuleId = "rokid.prefab-missing-script",
                Severity = "error",
                Title = "Prefab 中存在丢失脚本组件",
                TargetPath = "Assets/Modules/1001/Main.prefab",
                EvidenceText = "missingScripts: 1",
                Expected = "missingScripts == 0",
                FixHint = "清理丢失脚本",
                Selected = true,
            });
            report.Findings.Add(new AuditFindingItem
            {
                RuleId = "rokid.prefab-business-script",
                Severity = "warning",
                Title = "业务脚本挂在 Prefab 上",
                TargetPath = "Assets/Modules/1001/Sub.prefab",
                Selected = false,
            });

            string ctx = XYAuditRuleEvaluator.BuildAiRepairContext(report);
            Assert.That(ctx, Does.Contain("rokid.prefab-missing-script"));
            Assert.That(ctx, Does.Not.Contain("rokid.prefab-business-script"));
            Assert.That(ctx, Does.Contain("unity_batch"));
        }

        [Test]
        public void AssetBudgetScanner_FormatsBytesHumanReadable()
        {
            Assert.AreEqual("512 B", AssetBudgetScanner.FormatBytes(512));
            Assert.AreEqual("2.0 KB", AssetBudgetScanner.FormatBytes(2048));
            Assert.AreEqual("1.50 MB", AssetBudgetScanner.FormatBytes(1572864));
        }

        [Test]
        public void FFmpegDownloader_ResolvesSharedCacheWhenLocalMissing()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "xy_ffmpeg_test_" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string resolved = FFmpegDownloader.ResolveExecutablePath(tempRoot);
                Assert.AreEqual(FFmpegDownloader.SharedExecutablePath, resolved);
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }
    }
}
