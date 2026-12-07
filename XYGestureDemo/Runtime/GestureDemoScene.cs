using UnityEngine;
#if UNITY_EDITOR
using XY.GestureDemo.DualHandShooting;
using XY.GestureDemo.HandThrow;
#endif

namespace XY.GestureDemo
{
    public sealed class GestureDemoScene : MonoBehaviour
    {
        public Camera view;
        public GameObject ground, leftShot, rightShot, throwBall;
        public Transform targetFace, landingMarker;
#if UNITY_EDITOR
        private DualHandShootingController shooting;
        private UThrowManager throwing;
        private GameObject ball;
        private int hits, throws;
        private bool throwMode;
        private float flashUntil;
        private string throwStatus;

        private void Start()
        {
            shooting = gameObject.AddComponent<DualHandShootingController>();
            shooting.Initialize(view, leftShot, rightShot, 1 << targetFace.gameObject.layer);
            shooting.ShotHit += Hit;
            throwing = new GameObject("Throw input").AddComponent<UThrowManager>();
            throwing.transform.SetParent(transform, false);
            throwing.SetCamera(view);
            throwing.SetGround(ground);
            throwing.ApplySettings(UThrowToolSettings.GripAndThrow);
            throwing.SetThrowFinishedAction(Finished);
            SetMode(false);
        }

        private void Hit(DualHandShotHit hit)
        {
            hits++;
            flashUntil = Time.time + 0.18f;
        }

        private void Finished(GameObject item, Vector3 position)
        {
            throws++;
            landingMarker.position = new Vector3(position.x, 0.025f, position.z);
            landingMarker.gameObject.SetActive(true);
            throwStatus = "已落地 · 可再次抛掷";
            ball = null;
            PrepareBall();
        }

        private void PrepareBall()
        {
            ball = Instantiate(throwBall);
            throwing.SetTarget(ball);
            var events = ball.GetComponent<UThrowItem>();
            events.grabAction += _ => throwStatus = "掌心持有";
            events.throwAction += _ => throwStatus = "飞行中";
            events.landAction += _ => throwStatus = "正在落地";
        }

        private void SetMode(bool useThrow)
        {
            throwMode = useThrow;
            shooting.SetShootingEnabled(!useThrow);
            var input = GetComponent<DualHandEditorInput>();
            if (input != null) input.showOverlay = !useThrow;
            throwing.gameObject.SetActive(useThrow);
            view.transform.SetPositionAndRotation(new Vector3(useThrow ? 3f : -3f, 1.45f, -3f),
                Quaternion.Euler(useThrow ? 9f : 0f, 0f, 0f));
            if (useThrow)
            {
                throwStatus = "等待拿取";
                PrepareBall();
            }
            else
            {
                throwing.SetTarget(null);
                if (ball != null) Destroy(ball);
                ball = null;
            }
        }

        private void Update()
        {
            targetFace.localScale = Time.time < flashUntil ? new Vector3(1.18f, 1.18f, 1f) : Vector3.one;
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(Screen.width - 256, 12, 244, 180), GUI.skin.box);
            GUILayout.Label("Rokid 手势演示");
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(!throwMode, "双手射击", GUI.skin.button) && throwMode) SetMode(false);
            if (GUILayout.Toggle(throwMode, "手势抛掷", GUI.skin.button) && !throwMode) SetMode(true);
            GUILayout.EndHorizontal();
            if (throwMode)
            {
                GUILayout.Label($"完成 {throws} 次　{throwStatus}");
                GUILayout.Label("按住 G 拿取，按 J 模拟完整挥手");
                if (GUILayout.Button("模拟一次抛掷")) throwing.GetComponent<UThrow>().SimulateThrow();
            }
            else
            {
                GUILayout.Label($"命中 {hits} 次");
                GUILayout.Label("按住 L / R，或勾选左上角的手。");
            }
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            if (shooting != null) shooting.ShotHit -= Hit;
            if (ball != null) Destroy(ball);
        }
#endif
    }
}
