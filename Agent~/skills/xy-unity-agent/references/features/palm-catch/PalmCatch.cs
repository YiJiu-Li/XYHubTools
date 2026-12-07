using System;
using System.Collections.Generic;
using UnityEngine;

namespace XY.UxrGestures
{
    public sealed class PalmCatch : MonoBehaviour
    {
        public event Action<GameObject> Caught, Missed;
        [Min(.01f)] public float interval = .2f;
        public Vector2 spawnHalfSize = new Vector2(1.5f, 1.5f);
        [Min(.01f)] public float fallSpeed = .5f;
        public float height = 1f;
        [Tooltip("World-space drop from spawn before a miss. Zero disables the limit.")]
        [Min(0f)] public float maxDropDistance = 10f;
        [Min(0)] public float catchDisplaySeconds = 1f;
        private readonly List<CatchItem> pool = new List<CatchItem>();
        private Collider palm;
        private Transform ground;
        private float timer;
        private int nextSlot;

        public void Begin(GameObject[] prefabs, Collider palmTrigger, Transform floor, int poolSize = 10)
        {
            if (prefabs == null || prefabs.Length == 0 || palmTrigger == null || floor == null || poolSize < 1)
                throw new ArgumentException("Provide item prefabs, a palm trigger, a ground root and a positive pool size.");
            foreach (var prefab in prefabs)
                if (prefab == null) throw new ArgumentException("Missing catch-item prefab.");
            Stop();
            palm = palmTrigger;
            palm.isTrigger = true;
            ground = floor;
            for (int i = 0; i < poolSize; i++)
            {
                var go = Instantiate(prefabs[i % prefabs.Length], transform, false);
                if (!go.TryGetComponent(out CatchItem item)) item = go.AddComponent<CatchItem>();
                item.Bind(this);
                pool.Add(item);
            }
        }

        private void Update()
        {
            timer -= Time.deltaTime;
            if (timer > 0 || pool.Count == 0) return;
            timer = Mathf.Max(.01f, interval);
            for (int offset = 0; offset < pool.Count; offset++)
            {
                int slot = (nextSlot + offset) % pool.Count;
                var item = pool[slot];
                if (item == null || item.Busy) continue;
                nextSlot = (slot + 1) % pool.Count;
                var local = new Vector3(UnityEngine.Random.Range(-spawnHalfSize.x,spawnHalfSize.x),height,
                    UnityEngine.Random.Range(-spawnHalfSize.y,spawnHalfSize.y));
                item.Spawn(transform.TransformPoint(local));
                break;
            }
        }

        internal bool IsPalm(Collider other) => other == palm;
        internal bool IsFloor(Collider other) => ground != null && other.transform.IsChildOf(ground);
        internal void Report(GameObject item, bool caught)
        {
            if (caught) Caught?.Invoke(item);
            else Missed?.Invoke(item);
        }
        public void Stop()
        {
            foreach (var item in pool)
                if (item != null) { item.gameObject.SetActive(false); Destroy(item.gameObject); }
            pool.Clear();
            timer = 0;
            nextSlot = 0;
        }
        private void OnDisable() => Stop();
    }
}
