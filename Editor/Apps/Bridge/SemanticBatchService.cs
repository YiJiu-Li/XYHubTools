using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObj = UnityEngine.Object;
using Row = Framework.XYEditor.Bridge.SemanticBatchCore.Row;

namespace Framework.XYEditor.Bridge
{
    internal static class SemanticBatchService
    {
        [Serializable] sealed class Request { public string[] specs=null; public string planId=null; }
        static SemanticBatchService() {
            EditorApplication.playModeStateChanged += _ => SemanticBatchCore.Invalidate();
        }
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        internal static string Handle(string op,string message,string project,string session)
        {
            try {
                Require(!string.IsNullOrEmpty(message) && message.Length<=256*1024,"Invalid request length");
                var q=JsonUtility.FromJson<Request>(message);
                Require(q!=null,"Request missing");
                if(op=="batch_plan") return Json(SemanticBatchCore.Plan(project,session,q.specs,Inspect),project,session);
                Require(op=="batch_apply","Unknown semantic operation");
                return Json(SemanticBatchCore.Apply(project,session,q.planId,Inspect,Write,Read),project,session);
            } catch(Exception e){return XyJ.Fail(e.Message);}
        }
        internal static string Single(string spec,string project,string session)
        {
            try {
                var p=SemanticBatchCore.Plan(project,session,new[]{spec},Inspect);
                return Json(p.Ok ? SemanticBatchCore.Apply(project,session,p.PlanId,Inspect,Write,Read):p,project,session);
            } catch(Exception e){return XyJ.Fail(e.Message);}
        }
        static void Require(bool b,string msg){if(!b)throw new InvalidOperationException(msg);}
        static string Q(string s)=>XyJ.Q(s);
        static string N(double d){
            Require(!double.IsNaN(d)&&!double.IsInfinity(d),"Non-finite number");
            return d.ToString("R",Inv);
        }
        static string F(float x) {Require(!float.IsNaN(x)&&!float.IsInfinity(x),"Non-finite float");return x.ToString("R",Inv);}
        static float ParseF(string s){float f; Require(float.TryParse(s,NumberStyles.Float,Inv,out f)&&!float.IsNaN(f)&&!float.IsInfinity(f),"Expected finite float");return f;}
        static void EnvironmentGuard(){
            Require(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "Play/runtime instances, mode transitions, compilation and asset updates are unsupported");
            Require(PrefabStageUtility.GetCurrentPrefabStage()==null,"Prefab stage unsupported; close it or use a dedicated prefab tool");
        }
        static bool TryPersistent(UObj o,out string id){
            var g=GlobalObjectId.GetGlobalObjectIdSlow(o); id=g.ToString();
            // An untitled scene can round-trip in memory while its asset GUID is still zero.
            return g.identifierType!=0 && g.targetObjectId!=0 && !g.assetGUID.Equals(default(UnityEditor.GUID)) &&
                GlobalObjectId.GlobalObjectIdentifierToObjectSlow(g)==o;
        }
        static string Identity(UObj o){
            string id;return TryPersistent(o,out id)?"gid:"+id:"iid:"+o.GetInstanceID().ToString(Inv);
        }
        static GameObject Find(string s)
        {
            Require(!string.IsNullOrWhiteSpace(s),"Explicit target required; selection is not a target");
            Require(!s.StartsWith("Assets/",StringComparison.Ordinal) && !s.StartsWith("prefab:",StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("runtime:",StringComparison.OrdinalIgnoreCase),"Target is not an edit-mode scene object");
            if(s.StartsWith("gid:",StringComparison.Ordinal) || s.StartsWith("iid:",StringComparison.Ordinal)){
                UObj obj=null;int n; GlobalObjectId gid;
                if(s.StartsWith("iid:",StringComparison.Ordinal) && int.TryParse(s.Substring(4),NumberStyles.Integer,Inv,out n))obj=EditorUtility.InstanceIDToObject(n);
                if(s.StartsWith("gid:",StringComparison.Ordinal) && GlobalObjectId.TryParse(s.Substring(4),out gid) &&
                    !gid.assetGUID.Equals(default(UnityEditor.GUID)))obj=GlobalObjectId.GlobalObjectIdentifierToObjectSlow(gid);
                Require(obj is GameObject && !EditorUtility.IsPersistent(obj),"Not a live scene GameObject");
                return (GameObject)obj;
            }
            string scene=null;
            if(s.StartsWith("scene:",StringComparison.Ordinal)){
                int cut=s.IndexOf("::",StringComparison.Ordinal);Require(cut>6,"Expected scene:Assets/X.unity::Root/Child");
                scene=s.Substring(6,cut-6);s=s.Substring(cut+2);
            }
            GameObject match=null;
            for(int i=0;i<SceneManager.sceneCount;i++){
                var sc=SceneManager.GetSceneAt(i);
                if(!sc.IsValid() || !sc.isLoaded || EditorSceneManager.IsPreviewScene(sc) || (scene!=null && sc.path!=scene))continue;
                foreach(var root in sc.GetRootGameObjects()) foreach(var tr in root.GetComponentsInChildren<Transform>(true)){
                    if((scene!=null || s.Contains("/")) ? XyGo.Path(tr)!=s : tr.name!=s) continue;
                    Require(match==null,"Ambiguous scene object (includes inactive objects and additive scenes); use gid:/iid: or scene:path::hierarchy");
                    match=tr.gameObject;
                }
            }
            Require(match!=null,"Scene object not found");return match;
        }
        static void EnsureGameObjectTarget(GameObject go)
        {
            var sc=go.scene;
            Require(sc.IsValid() && sc.isLoaded && !EditorSceneManager.IsPreviewScene(sc) &&
                PrefabStageUtility.GetPrefabStage(go)==null && !EditorUtility.IsPersistent(go),
                "Prefab assets, preview/stage and non-scene targets are unsupported");
            for(var tr=go.transform;tr!=null;tr=tr.parent)
                Require((tr.gameObject.hideFlags & (HideFlags.NotEditable|HideFlags.DontSaveInEditor))==0,"Target hierarchy not editable");
            if(!string.IsNullOrEmpty(sc.path)){
                Require(sc.path.StartsWith("Assets/",StringComparison.Ordinal) && AssetDatabase.IsOpenForEdit(sc.path,StatusQueryOptions.UseCachedIfPossible) &&
                    File.Exists(sc.path) && (File.GetAttributes(sc.path)&FileAttributes.ReadOnly)==0,"Scene not open for edit");
            }
        }
        static void EnsureTarget(GameObject go, Component c)
        {
            EnsureGameObjectTarget(go);
            Require(!EditorUtility.IsPersistent(c),"Prefab assets, preview/stage and non-scene targets are unsupported");
            Require((c.hideFlags & (HideFlags.NotEditable|HideFlags.DontSaveInEditor))==0,"Component not editable");
            Require(!PrefabUtility.IsPartOfImmutablePrefab(c),"Immutable prefab object");
        }
        static SerializedProperty Lookup(SerializedObject so,string field)
        {
            var exact=so.FindProperty(field);
            if(exact!=null || string.IsNullOrEmpty(field) || !char.IsLower(field[0]))return exact;
            return so.FindProperty("m_"+char.ToUpperInvariant(field[0])+field.Substring(1));
        }
        static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.Ordinal) {
            "m_Script","m_GameObject","m_ObjectHideFlags","m_CorrespondingSourceObject","m_PrefabInstance",
            "m_PrefabAsset","m_Father","m_Children","m_RootOrder","m_Component"
        };
        static string MapGameObjectOp(string path)
        {
            switch (path)
            {
                case "activeSelf":
                case "m_IsActive":
                case "GameObject.activeSelf":
                case "GameObject.m_IsActive":
                    return "m_IsActive";
                case "tag":
                case "m_TagString":
                case "GameObject.tag":
                case "GameObject.m_TagString":
                    return "m_TagString";
                case "layer":
                case "m_Layer":
                case "GameObject.layer":
                case "GameObject.m_Layer":
                    return "m_Layer";
                case "addComponent":
                case "GameObject.addComponent":
                    return "__addComponent";
                case "removeMissingScripts":
                case "GameObject.removeMissingScripts":
                    return "__removeMissingScripts";
                default:
                    return null;
            }
        }

        static Type ResolveComponentType(string name)
        {
            string s = (name ?? "").Trim();
            Require(s.Length > 0, "Expected component type name");
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(s, false);
                if (t != null && typeof(Component).IsAssignableFrom(t) && !typeof(Transform).IsAssignableFrom(t) && !t.IsAbstract) return t;
            }
            Type found = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                {
                    if (t.Name == s && typeof(Component).IsAssignableFrom(t) && !typeof(Transform).IsAssignableFrom(t) && !t.IsAbstract)
                    {
                        Require(found == null, "Ambiguous component type name; use full namespace");
                        found = t;
                    }
                }
            }
            Require(found != null, "Component type not found: " + s);
            return found;
        }

        static Row Inspect(string spec)
        {
            EnvironmentGuard();
            Require(spec!=null && spec.Length<=8192,"Missing or oversized property spec");
            var parts=spec.Split(new[]{'|'},3);Require(parts.Length==3,"Expected object|[Component.]property|value");
            var go=Find(parts[0].Trim());string path=parts[1].Trim();
            Require(path.Length>0 && !path.Contains("Array."),"Empty/array property unsupported");

            string goOp = MapGameObjectOp(path);
            if (goOp != null)
            {
                EnsureGameObjectTarget(go);
                string oid = Identity(go);
                string scope = oid.StartsWith("gid:") ? "scenePersistent" : "sceneSession";
                if (goOp == "__addComponent")
                {
                    Type compType = ResolveComponentType(parts[2]);
                    var existing = go.GetComponent(compType);
                    return new Row
                    {
                        Spec = spec, Scope = scope, ObjectId = oid, ComponentId = oid + "#go",
                        GoAnchor = go, ComponentAnchor = go, GoInstance = go.GetInstanceID(), ComponentInstance = go.GetInstanceID(),
                        Scene = go.scene.path, SceneHandle = go.scene.handle, Path = XyGo.Path(go.transform),
                        Property = goOp, Type = "GameObject:addComponent",
                        // Unity can return a fresh missing-component wrapper that compares equal to null.
                        OldLink = existing != null ? existing : null, Old = existing != null ? Q(compType.FullName) : Q("absent"),
                        Next = Q(compType.FullName)
                    };
                }
                if (goOp == "__removeMissingScripts")
                {
                    Require(bool.TryParse(parts[2].Trim(), out bool confirm) && confirm, "Expected true for removeMissingScripts");
                    int missingCount = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
                    return new Row
                    {
                        Spec = spec, Scope = scope, ObjectId = oid, ComponentId = oid + "#go",
                        GoAnchor = go, ComponentAnchor = go, GoInstance = go.GetInstanceID(), ComponentInstance = go.GetInstanceID(),
                        Scene = go.scene.path, SceneHandle = go.scene.handle, Path = XyGo.Path(go.transform),
                        Property = goOp, Type = "GameObject:removeMissingScripts",
                        Old = missingCount.ToString(Inv), Next = "0"
                    };
                }
                if (goOp == "m_Layer")
                {
                    Require(int.TryParse(parts[2].Trim(), NumberStyles.Integer, Inv, out int layerVal) && layerVal >= 0 && layerVal <= 31,
                        "Layer must be an integer in 0..31");
                    return new Row
                    {
                        Spec = spec, Scope = scope, ObjectId = oid, ComponentId = oid + "#go",
                        GoAnchor = go, ComponentAnchor = go, GoInstance = go.GetInstanceID(), ComponentInstance = go.GetInstanceID(),
                        Scene = go.scene.path, SceneHandle = go.scene.handle, Path = XyGo.Path(go.transform),
                        Property = goOp, Type = "GameObject:Layer",
                        Old = go.layer.ToString(Inv), Next = layerVal.ToString(Inv)
                    };
                }
                using (var so = new SerializedObject(go))
                {
                    var p = so.FindProperty(goOp);
                    Require(p != null && p.editable, "GameObject property unavailable: " + goOp);
                    if (goOp == "m_TagString")
                    {
                        string tagVal = parts[2].Trim();
                        Require(Array.IndexOf(UnityEditorInternal.InternalEditorUtility.tags, tagVal) >= 0,
                            "Unknown Unity tag: " + tagVal);
                    }
                    return new Row
                    {
                        Spec = spec, Scope = scope, ObjectId = oid, ComponentId = oid + "#go",
                        GoAnchor = go, ComponentAnchor = go, GoInstance = go.GetInstanceID(), ComponentInstance = go.GetInstanceID(),
                        Scene = go.scene.path, SceneHandle = go.scene.handle, Path = XyGo.Path(go.transform),
                        Property = goOp, Type = "GameObject:" + p.propertyType,
                        Old = ConvertValue(p, null, null, false, false),
                        Next = ConvertValue(p, null, parts[2], true, false)
                    };
                }
            }
            Component match=null;string actual=null;
            var components=go.GetComponents<Component>().Where(c=>c!=null).ToArray();
            // Deduce the longest explicit type prefix from this object; if no prefix, search all components.
            string prefix=components.SelectMany(c=>new[]{c.GetType().FullName,c.GetType().Name})
                .Where(t=>path.StartsWith(t+".",StringComparison.Ordinal)).OrderByDescending(t=>t.Length).FirstOrDefault();
            foreach(var c in components){
                if(prefix!=null && c.GetType().FullName!=prefix && c.GetType().Name!=prefix)continue;
                using(var so=new SerializedObject(c)){
                    var p=Lookup(so,prefix==null?path:path.Substring(prefix.Length+1));
                    if(p==null)continue;
                    Require(match==null,"Ambiguous component/property (multiple matching components)");
                    match=c;actual=p.propertyPath;
                }
            }
            Require(match!=null,"Component or serialized property not found");
            Require(!Protected.Contains(actual.Split('.')[0]),"Structural/metadata properties unsupported");
            EnsureTarget(go,match);
            using(var so=new SerializedObject(match)){
                var p=so.FindProperty(actual);Require(p!=null && p.editable && !p.hasMultipleDifferentValues,"Property is not editable or has mixed values");
                string oid=Identity(go),cid=Identity(match);
                return new Row{ Spec=spec, Scope=cid.StartsWith("gid:") && oid.StartsWith("gid:")?"scenePersistent":"sceneSession",
                    ObjectId=oid, ComponentId=cid, GoAnchor=go,ComponentAnchor=match,OldLink=p.propertyType==SerializedPropertyType.ObjectReference?p.objectReferenceValue:null,
                    GoInstance=go.GetInstanceID(), ComponentInstance=match.GetInstanceID(),
                    Scene=go.scene.path,SceneHandle=go.scene.handle,Path=XyGo.Path(go.transform),Property=actual,
                    Type=p.propertyType+":"+p.type,Old=ConvertValue(p,match,null,false,false),Next=ConvertValue(p,match,parts[2],true,false) };
            }
        }
        static Type FieldType(Component c,string path)
        {
            // Built-in PPtr text does not prove a CLR assignment type. Reject it instead of guessing.
            Type t=c.GetType();
            foreach(string segment in path.Split('.')){
                FieldInfo f=null;
                for(var baseType=t;baseType!=null && f==null;baseType=baseType.BaseType)
                    f=baseType.GetField(segment,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly);
                Require(f!=null,"CLR field type cannot be proven");t=f.FieldType;
            }
            return t;
        }
        static UObj ResolveAsset(string text,Type type)
        {
            string s=text.Trim(); Require(s.Length>0,"Empty reference is not a clear; use explicit null");
            if(s=="null") return null;
            UObj obj=null;
            if(s.StartsWith("gid:",StringComparison.Ordinal)){
                GlobalObjectId g;Require(GlobalObjectId.TryParse(s.Substring(4),out g),"Invalid asset global ID");
                obj=GlobalObjectId.GlobalObjectIdentifierToObjectSlow(g);
            } else {
                string path=s;
                if(s.StartsWith("guid:",StringComparison.Ordinal))path=AssetDatabase.GUIDToAssetPath(s.Substring(5));
                else if(!s.StartsWith("Assets/",StringComparison.Ordinal) && !s.StartsWith("Packages/",StringComparison.Ordinal)){
                    Require(!s.Contains("/") && !s.Contains("\\") && !s.Contains(":"),"Use exact asset path/GUID");
                    // Short names are not a stable input namespace (sub-assets can also share names).
                    throw new InvalidOperationException("Ambiguous/unqualified asset; use exact Assets/... path, guid: or gid:");
                }
                Require((path.StartsWith("Assets/",StringComparison.Ordinal)||path.StartsWith("Packages/",StringComparison.Ordinal)) &&
                    !path.Contains("\\") && !path.Split('/').Any(x=>x.Length==0||x=="."||x==".."),"Invalid asset path");
                obj=AssetDatabase.LoadMainAssetAtPath(path);
                Require(obj!=null && AssetDatabase.GetAssetPath(obj)==path,"Asset path missing, case mismatch or no main object");
            }
            Require(obj!=null && EditorUtility.IsPersistent(obj) && type.IsInstanceOfType(obj),"Missing asset or incompatible reference type");
            string id;Require(TryPersistent(obj,out id),"Asset lacks a stable identity");return obj;
        }
        static string ConvertValue(SerializedProperty p, Component owner,string raw,bool input,bool assign)
        {
            string s=input?raw.Trim():"";
            switch(p.propertyType){
                case SerializedPropertyType.Boolean:{
                    bool b=p.boolValue;
                    if(input){Require(bool.TryParse(s,out b),"Expected true or false");if(assign)p.boolValue=b;}return b?"true":"false";}
                case SerializedPropertyType.Integer:{
                    Require(p.type=="int" || p.type=="SInt32","Only signed Int32 is supported");
                    int n=p.intValue;if(input){Require(int.TryParse(s,NumberStyles.Integer,Inv,out n),"Expected signed Int32");if(assign)p.intValue=n;}
                    return n.ToString(Inv);}
                case SerializedPropertyType.Float:{
                    if(p.type=="double"){double d=p.doubleValue;if(input)Require(double.TryParse(s,NumberStyles.Float,Inv,out d),"Expected double");
                        var j=N(d);if(assign)p.doubleValue=d;return j;}
                    Require(p.type=="float","Unsupported floating-point representation");
                    float f=input?ParseF(s):p.floatValue;if(assign)p.floatValue=f;return F(f);}
                case SerializedPropertyType.Enum:{
                    var t=FieldType(owner,p.propertyPath);
                    Require(t.IsEnum && Enum.GetUnderlyingType(t)==typeof(int) && !t.IsDefined(typeof(FlagsAttribute),false),
                        "Only non-flags, signed Int32 CLR enums are supported");
                    int value=p.intValue;
                    if(input && !int.TryParse(s,NumberStyles.Integer,Inv,out value)){
                        Require(Enum.IsDefined(t,s),"Unknown enum name");value=(int)Enum.Parse(t,s);
                    }
                    Require(Enum.IsDefined(t,value),"Unknown enum integer");if(assign)p.intValue=value;
                    return value.ToString(Inv);}
                case SerializedPropertyType.String: if(assign)p.stringValue=raw;return Q(input?raw:p.stringValue);
                case SerializedPropertyType.Vector2:
                case SerializedPropertyType.Vector3:
                case SerializedPropertyType.Vector4:
                case SerializedPropertyType.Color:{
                    float[] v;
                    if(p.propertyType==SerializedPropertyType.Vector2){var x=p.vector2Value;v=new[]{x.x,x.y};}
                    else if(p.propertyType==SerializedPropertyType.Vector3){var x=p.vector3Value;v=new[]{x.x,x.y,x.z};}
                    else if(p.propertyType==SerializedPropertyType.Vector4){var x=p.vector4Value;v=new[]{x.x,x.y,x.z,x.w};}
                    else {var x=p.colorValue;v=new[]{x.r,x.g,x.b,x.a};}
                    if(input){var a=s.Split(',');Require(a.Length==v.Length,"Wrong number of vector/color components");v=a.Select(ParseF).ToArray();}
                    if(assign){
                        if(p.propertyType==SerializedPropertyType.Vector2)p.vector2Value=new Vector2(v[0],v[1]);
                        else if(p.propertyType==SerializedPropertyType.Vector3)p.vector3Value=new Vector3(v[0],v[1],v[2]);
                        else if(p.propertyType==SerializedPropertyType.Vector4)p.vector4Value=new Vector4(v[0],v[1],v[2],v[3]);
                        else p.colorValue=new Color(v[0],v[1],v[2],v[3]);
                    }
                    return "["+string.Join(",",v.Select(F))+"]";}
                case SerializedPropertyType.ObjectReference:{
                    var field=FieldType(owner,p.propertyPath);Require(typeof(UObj).IsAssignableFrom(field),"Not a serialized Unity object field");
                    var o=input?ResolveAsset(raw,field):p.objectReferenceValue;
                    Require(input || o!=null || p.objectReferenceInstanceIDValue==0,"Broken existing reference; cannot prove its baseline");
                    if(assign)p.objectReferenceValue=o;return o==null?"null":Q(Identity(o));}
                default:throw new InvalidOperationException("Unsupported semantic property type: "+p.propertyType);
            }
        }
        static GameObject ResolveGoRow(Row r)
        {
            EnvironmentGuard();
            var go = EditorUtility.InstanceIDToObject(r.GoInstance) as GameObject;
            Require(go != null && ReferenceEquals(go, r.GoAnchor) && Identity(go) == r.ObjectId &&
                go.scene.handle == r.SceneHandle && go.scene.path == r.Scene &&
                XyGo.Path(go.transform) == r.Path, "Resolved GameObject target changed");
            EnsureGameObjectTarget(go);
            return go;
        }
        static Component ResolveRow(Row r)
        {
            EnvironmentGuard();var c=EditorUtility.InstanceIDToObject(r.ComponentInstance) as Component;
            Require(c!=null && ReferenceEquals(c,r.ComponentAnchor) && ReferenceEquals(c.gameObject,r.GoAnchor) && c.gameObject.GetInstanceID()==r.GoInstance && Identity(c)==r.ComponentId &&
                Identity(c.gameObject)==r.ObjectId && c.gameObject.scene.handle==r.SceneHandle &&
                c.gameObject.scene.path==r.Scene && XyGo.Path(c.transform)==r.Path,"Resolved target changed");
            EnsureTarget(c.gameObject,c);return c;
        }
        static void Write(Row r)
        {
            if (r.Type.StartsWith("GameObject:", StringComparison.Ordinal))
            {
                var go = ResolveGoRow(r);
                string raw = r.Spec.Split(new[] { '|' }, 3)[2];
                if (r.Property == "__addComponent")
                {
                    Type compType = ResolveComponentType(raw);
                    Require(go.GetComponent(compType) == null, "Component already present after preflight");
                    var added = Undo.AddComponent(go, compType);
                    Require(added != null && added.gameObject == go, "Component creation failed");
                    r.AddedComponent = added;
                    return;
                }
                if (r.Property == "__removeMissingScripts")
                {
                    Require(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go).ToString(Inv) == r.Old, "Baseline changed");
                    Undo.RegisterCompleteObjectUndo(go, "Remove Missing Scripts");
                    GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
                    return;
                }
                if (r.Property == "m_Layer")
                {
                    Require(int.TryParse(raw.Trim(), NumberStyles.Integer, Inv, out int layerVal) && layerVal >= 0 && layerVal <= 31, "Layer must be 0..31");
                    Require(go.layer.ToString(Inv) == r.Old && layerVal.ToString(Inv) == r.Next, "Baseline or input changed");
                    Undo.RecordObject(go, "Semantic Batch Layer");
                    go.layer = layerVal;
                    return;
                }
                using (var so = new SerializedObject(go))
                {
                    var p = so.FindProperty(r.Property);
                    Require(p != null && p.editable, "Missing/read-only property");
                    Require(ConvertValue(p, null, null, false, false) == r.Old && ConvertValue(p, null, raw, true, false) == r.Next, "Baseline or input changed");
                    ConvertValue(p, null, raw, true, true);
                    so.ApplyModifiedProperties();
                }
                return;
            }
            var c=ResolveRow(r);
            using(var so=new SerializedObject(c)){
                var p=so.FindProperty(r.Property);Require(p!=null && p.editable,"Missing/read-only property");
                string raw=r.Spec.Split(new[]{'|'},3)[2];
                Require(ConvertValue(p,c,null,false,false)==r.Old && ConvertValue(p,c,raw,true,false)==r.Next,"Baseline or input changed");
                // ApplyModifiedProperties records the undo/prefab override. Do not save a scene or an asset.
                ConvertValue(p,c,raw,true,true);
                so.ApplyModifiedProperties();
            }
        }
        static string Read(Row r)
        {
            if (r.Type.StartsWith("GameObject:", StringComparison.Ordinal))
            {
                var go = ResolveGoRow(r);
                if (r.Property == "__addComponent")
                {
                    Type compType = ResolveComponentType(r.Spec.Split(new[] { '|' }, 3)[2]);
                    var expected = (r.AddedComponent ?? r.OldLink) as Component;
                    return expected && expected.gameObject == go && go.GetComponents(compType).Any(c => c == expected)
                        ? Q(compType.FullName) : Q("absent");
                }
                if (r.Property == "__removeMissingScripts")
                    return GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go).ToString(Inv);
                if (r.Property == "m_Layer")
                    return go.layer.ToString(Inv);
                using (var so = new SerializedObject(go))
                {
                    so.Update();
                    var p = so.FindProperty(r.Property);
                    Require(p != null, "Readback unavailable");
                    return ConvertValue(p, null, null, false, false);
                }
            }
            var c=ResolveRow(r);
            using(var so=new SerializedObject(c)){so.Update();var p=so.FindProperty(r.Property);
                Require(p!=null && r.Type==p.propertyType+":"+p.type,"Readback unavailable");return ConvertValue(p,c,null,false,false);}
        }
        static string Json(SemanticBatchCore.Report r,string project,string session)
        {
            var a=new List<string>();
            for(int i=0;i<r.Rows.Length;i++){
                var x=r.Rows[i];string fields=x==null?"":",\"scope\":"+Q(x.Scope)+",\"objectId\":"+Q(x.ObjectId)+",\"componentId\":"+Q(x.ComponentId)+
                    ",\"scene\":"+Q(x.Scene)+",\"path\":"+Q(x.Path)+",\"property\":"+Q(x.Property)+",\"propertyType\":"+Q(x.Type)+
                    ",\"oldValue\":"+x.Old+",\"newValue\":"+x.Next;
                a.Add("{\"index\":"+i+",\"status\":"+Q(r.States[i])+fields+(r.Reasons[i]==null?"":",\"reason\":"+Q(r.Reasons[i]))+"}");
            }
            return "{\"ok\":"+(r.Ok?"true":"false")+",\"projectPath\":"+Q(project)+",\"editorSessionId\":"+Q(session)+
                (r.PlanId==null?"":",\"planId\":"+Q(r.PlanId))+
                (r.Error==null?"":",\"error\":"+Q(r.Error))+",\"writeAttempts\":"+r.Attempts+",\"results\":["+string.Join(",",a)+"]}";
        }
    }
}
