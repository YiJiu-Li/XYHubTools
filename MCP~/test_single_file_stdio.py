"""Standalone MCP client: one script, no project checkout/CWD imports/config/real home/Unity."""
import json, os, pathlib, shutil, subprocess, sys, tempfile
D=pathlib.Path(__file__).resolve().parent
def test(source,folder):
    folder.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=folder) as t:
        t=pathlib.Path(t);installed=t/'standalone';installed.mkdir();script=installed/'xy_mcp_server.py'
        shutil.copyfile(source,script);home=t/'isolated-profile';home.mkdir();tmp=t/'tmp';tmp.mkdir()
        proj=t/'Project';(proj/'Assets'/'Sample').mkdir(parents=True);(proj/'ProjectSettings').mkdir();(proj/'ProjectSettings'/'ProjectVersion.txt').write_text('m_EditorVersion: 2022.3.53f1')
        env={k:v for k,v in os.environ.items() if k not in ('PYTHONPATH','PYTHONHOME') and not k.startswith('XYBRIDGE_') and not k.startswith('XY_CONTEXT')}
        env.update(HOME=str(home),USERPROFILE=str(home),TEMP=str(tmp),TMP=str(tmp),PYTHONUTF8='1',PYTHONDONTWRITEBYTECODE='1')
        groups={'all':{'unity_module_context','unity_trace','unity_verify'},'scene':{'unity_module_context','unity_verify'},'events':{'unity_trace'},'core':set()}
        all3=groups['all'];results={}
        for group,exposed in groups.items():
            calls=[('initialize',{'protocolVersion':'2024-11-05','capabilities':{},'clientInfo':{'name':'isolated','version':'1'}}),('tools/list',{})]
            for name in sorted(all3):calls.append(('tools/call',dict(name=name,arguments={'__invalid__':True})))
            if 'unity_module_context' in exposed:calls.append(('tools/call',dict(name='unity_module_context',arguments=dict(projectPath=str(proj),module='Assets/Sample'))))
            # UTF8 explicitly set on Windows even under isolated interpreter flags.
            cmd=[sys.executable,'-I','-X','utf8','-B',str(script),'--transport=stdio']
            if group!='all':cmd+=['--group='+group]
            requests=''.join(json.dumps(dict(jsonrpc='2.0',id=i,method=m,params=p))+'\n' for i,(m,p) in enumerate(calls,1))
            proc=subprocess.run(cmd,input=requests.encode(),capture_output=True,timeout=25,cwd=installed,env=env)
            assert proc.returncode==0,(proc.returncode,proc.stderr[-800:])
            res=[json.loads(l) for l in proc.stdout.decode().splitlines()];assert [r['id'] for r in res]==list(range(1,len(calls)+1)),res
            assert 'serverInfo' in res[0]['result']
            tools=res[1]['result']['tools'];names=[x['name'] for x in tools]
            assert len(names)==len(set(names)) and set(names)&all3==exposed,(group,names)
            for tool in tools:
                if tool['name'] in exposed:
                    assert tool['inputSchema']['additionalProperties'] is False
            for r in res[2:5]:assert r['result']['isError'] is True,r
            if len(res)>5:assert not res[-1]['result']['isError'],res[-1]
            results[group]={'toolCount':len(names),'newTools':sorted(exposed),'invalidRejected':3,'validOfflineContext':len(res)>5}
        assert list(installed.iterdir())==[script];assert not list(home.iterdir()),list(home.iterdir())
        return results
import unittest
class StandaloneStdio(unittest.TestCase):
    def test_single_script_has_no_implicit_module_dependency(self):
        with tempfile.TemporaryDirectory() as folder:
            test(D/'xy_mcp_server.py', pathlib.Path(folder))
if __name__=='__main__': unittest.main()
