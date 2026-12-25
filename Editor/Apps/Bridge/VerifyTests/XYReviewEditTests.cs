using System;
using System.IO;
using Framework.XYEditor.AssetPipeline;
using Framework.XYEditor.Audit;
using Framework.XYEditor.VideoCompressor;
using NUnit.Framework;
using UnityEngine;

namespace Framework.XYEditor.Bridge.VerifyTests
{
    public class XYReviewEditTests
    {
        [TestCase("{\"rules\":[oops]}")]
        [TestCase("{\"rules\":[/*note*/]}")]
        [TestCase("{\"rules\":[true false]}")]
        [TestCase("{\"rules\":[true,]}")]
        [TestCase("{\"rules\":[\"unterminated")]
        [TestCase("{}{}")]
        [TestCase("{key:2}")]
        [TestCase("[1e+]")]
        public void MalformedRulesStopAtOffset(string input)
        {
            var ex = Assert.Throws<FormatException>(() => XYAuditRuleEvaluator.MiniJson.Parse(input));
            StringAssert.Contains("偏移", ex.Message);
        }

        [Test]
        public void CoverageRequiresTargetsRulesAndNoWarnings()
        {
            var report = new AuditRunReport();
            Assert.IsFalse(report.Complete);
            report.TargetCount = report.CandidateCount = 1;
            Assert.IsFalse(report.Complete);
            report.RulesEvaluated = 1;
            Assert.IsTrue(report.Complete);
            report.CandidateCount++;
            Assert.IsFalse(report.Complete);
            report.TargetCount++;
            report.Warnings.Add("skipped");
            Assert.IsFalse(report.Complete);
        }

        [TestCase("")]
        [TestCase("Assets/../Assets")]
        [TestCase("Assets/__XY_Missing_Budget_Directory__")]
        public void InvalidScopeCannotExpandToAllAssets(string path)
        {
            Assert.Throws<ArgumentException>(() => AssetBudgetScanner.ResolveFolder(path));
            Assert.AreEqual("Assets", AssetBudgetScanner.ResolveFolder("Assets/"));
        }

        [Test]
        public void BatchKeepsBothOutputsAndExistingFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "xy-budget-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string a = VideoCompressionCore.CreateOutputPath(Path.Combine(dir, "intro.mov"));
                File.WriteAllText(a, "first");
                string b = VideoCompressionCore.CreateOutputPath(Path.Combine(dir, "intro.mp4"));
                Assert.AreNotEqual(a, b);
                Assert.AreEqual("first", File.ReadAllText(a));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void MissingShaderRejected()
        {
            var template = ScriptableObject.CreateInstance<YZJ.ShaderMaterialTemplate>();
            try { Assert.IsNull(YZJ.ModelMaterialImporter.TemplateShader(template)); }
            finally { UnityEngine.Object.DestroyImmediate(template); }
        }

        [Test]
        public void ComponentFilterConflictsAreExplicit()
        {
            StringAssert.Contains("Conflicting component types",
                ComponentService.GetComponent("{\"target\":\"Target|Camera\",\"component_type\":\"Light\"}"));
        }
    }
}
