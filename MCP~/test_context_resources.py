"""ARMaz-style calls in an offline, synthetic project. No Editor/project script is loaded."""
import json
import tempfile
import unittest
from pathlib import Path
import xy_mcp_server as server


class Resources(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.module = 'Assets/Modules/com.example.demo7001'
        self.put('ProjectSettings/ProjectVersion.txt', 'm_EditorVersion: 2022.3.53f1')
        self.put(self.module+'/ModuleConfigAsset.asset', 'Ident: com.example.demo7001\n')
        self.put(self.module+'/Mats/env-7001.mat', 'Material:\n')
        self.put(self.module+'/DemoSky.cs', '''class DemoSky {
    public const string RES_SKYBOX = "env-7001";
    async Task OnEnterAsync() {
        await Util.Loader.LoadMaterial(RES_SKYBOX);
    }
}''')

    def put(self, rel, text):
        path = self.root/rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf8')

    def query(self, module=None, **options):
        return json.loads(server.handle('unity_module_context', dict(
            projectPath=str(self.root), module=module or self.module, mode='expand', **options)))

    def test_numeric_suffix_is_only_a_hint(self):
        hit = self.query('7001')
        self.assertIsNone(hit['modulePath'])
        self.assertEqual(hit['candidateCount'], 1)
        self.assertEqual(hit['candidates'][0]['modulePath'], self.module)
        self.assertTrue(hit['requiresExactSelection'])
        self.put('Assets/Modules/abc17001/test.asset', '')
        self.put('Assets/Modules/xyz7001/test.asset', '')
        hit = self.query('7001')
        self.assertEqual(hit['status'], 'ambiguous')
        self.assertEqual(hit['candidateCount'], 2)
        self.put('Assets/Modules/B/ModuleConfigAsset.asset', 'PoiCode: 7001\n')
        self.assertEqual(self.query('7001')['modulePath'], 'Assets/Modules/B')

    def test_constant_loader_name_and_file_line_evidence(self):
        data = self.query()
        row, = data['evidence']['resources']
        self.assertEqual((row['loader'], row['value'], row['line']),
                         ('Util.Loader.LoadMaterial', 'env-7001', 4))
        self.assertEqual(row['constant']['line'], 2)
        self.assertEqual(row['constant']['path'], self.module+'/DemoSky.cs')
        self.assertEqual(row['assetCandidates'], [self.module+'/Mats/env-7001.mat'])
        self.assertEqual(row['basis'], 'assetName')
        self.assertFalse(data['runtimeObserved'])
        self.assertEqual(data['evidence']['loaders'][0]['resourceKey'], 'env-7001')

    def test_duplicate_name_and_cross_point_are_candidates(self):
        self.put('Assets/Modules/B/env-7001.mat', '')
        evidence = self.query()['evidence']
        row, = evidence['resources']
        self.assertEqual(row['resolution'], 'ambiguous')
        self.assertEqual(len(row['assetCandidates']), 2)
        self.assertTrue(any(r['value']=='Assets/Modules/B/env-7001.mat' for r in evidence['crossPointRisks']))

    def test_no_false_constant_resolution(self):
        self.put(self.module+'/DemoSky.cs', '''class Other {
    public const string A="other";
}
class LoaderUser {
    // const string B="fake";
    const string C = "env" + "-7001";
    const string D = "env-7001";
    void Test(string D) {
        Util.Loader.LoadMaterial(A);
        Util.Loader.LoadMaterial(B);
        Util.Loader.LoadMaterial(C);
        Util.Loader.LoadMaterial(D);
        Util.Loader.LoadMaterial("env-" + suffix);
        Util.Loader.LoadMaterial(GetKey());
        Util.Loader.LoadMaterial(E);
    }
}''')
        self.put(self.module+'/Keys.cs', 'class Keys { public const string E="env-7001"; }')
        data = self.query()
        self.assertEqual(data['counts']['resources'], 0)
        self.assertEqual(data['counts']['loaders'], 7)
        self.assertTrue(any('dynamicKeys' in n for n in data['unknowns']))

    def test_explicit_type_across_files_and_duplicates(self):
        self.put(self.module+'/Keys.cs', 'static class Keys { public const string Sky=@"env-7001"; }')
        self.put(self.module+'/DemoSky.cs', '''class Test {
    void Foo() { Util.Loader.LoadMaterial(Keys.Sky); }
}''')
        row, = self.query()['evidence']['resources']
        self.assertEqual(row['constant']['path'], self.module+'/Keys.cs')
        self.put(self.module+'/More.cs', 'class Keys { const string Sky="other"; }')
        self.assertEqual(self.query()['counts']['resources'], 0)

    def test_unrelated_methods_and_resources_do_not_use_basename(self):
        self.put(self.module+'/DemoSky.cs', '''class Test {
    void Foo() { Custom.Load("env-7001"); Resources.Load("env-7001"); }
}''')
        self.assertEqual([r['assetCandidates'] for r in self.query()['evidence']['resources']], [[], []])

    def test_video_third_argument_case_extension_and_nested_commas(self):
        self.put(self.module+'/DemoSky.cs', '''class Test {
    const string FILE = "Intro.MP4";
    void Foo() {
        Util.Loader.LoadVideo(Make<A,B>(1, 2), "ignore,me", /* comma, */ FILE);
        Loader.LoadVideo(new[] {1, 2}, f => Call(f,1), "intro.mp4");
        LoadVideo("wrong.mp4", "x", "folder/INTRO.mp4");
    }
}''')
        path = self.module+'/Movies/inTro.mP4'
        self.put(path, '')
        self.put(self.module+'/Movies/Intro.mat', '')
        evidence = self.query()['evidence']
        self.assertEqual([r['value'] for r in evidence['resources']], ['Intro.MP4','intro.mp4','folder/INTRO.mp4'])
        self.assertEqual(evidence['resources'][0]['constant']['name'], 'FILE')
        self.assertTrue(all(r['argument']==3 for r in evidence['loaders']))
        for row in evidence['resources']:
            self.assertEqual(row['argument'], 3)
            self.assertEqual(row['assetCandidates'], [path])
            self.assertEqual(row['basis'], 'assetFileName')
        self.put('Assets/Modules/B/intro.mp4', '')
        self.assertTrue(all(r['resolution']=='ambiguous' for r in self.query()['evidence']['resources']))

    def test_argument_rules_are_specific_and_scoped_to_one_request(self):
        self.put(self.module+'/DemoSky.cs', '''class Test {
    void Foo() {
        Util.Loader.LoadAudio("not-a-key", "env-7001", "alternate");
        Other.Loader.LoadAudio("not-a-key", "unused", "env-7001");
        Custom.LoadVideo("not-a-key", "env-7001", "alternate");
    }
}''')
        rules = [dict(method='Loader.LoadAudio', argument=3),
                 dict(method='Util.Loader.LoadAudio', argument=2),
                 dict(method='Custom.LoadVideo', argument=2)]
        rows = self.query(loaderArguments=rules)['evidence']['resources']
        self.assertEqual([r['argument'] for r in rows], [2,3,2])
        self.assertTrue(all(r['assetCandidates']==[self.module+'/Mats/env-7001.mat'] for r in rows))
        self.assertEqual([r['argument'] for r in self.query()['evidence']['resources']], [1,1,3])
        for invalid in (rules+rules[:1], [dict(method='LoadAudio',argument=0)],
                        [dict(method='Load.*',argument=1)], [dict(method='LoadVideo',argument=False)]):
            self.assertFalse(self.query(loaderArguments=invalid)['ok'])

    def test_video_does_not_guess_dynamic_missing_or_named_argument(self):
        self.put(self.module+'/DemoSky.cs', '''class Test {
    void Foo() {
        Util.Loader.LoadVideo("wrong.mp4", "second", Make("third.mp4"));
        Util.Loader.LoadVideo("wrong.mp4", "second");
        Util.Loader.LoadVideo("wrong.mp4", "second", "third" + ".mp4");
        Util.Loader.LoadVideo(clip: "wrong.mp4", target: t, owner: "other");
    }
}''')
        data = self.query()
        self.assertEqual(data['counts']['loaders'], 4)
        self.assertEqual(data['counts']['resources'], 0)


if __name__ == '__main__':
    unittest.main()
