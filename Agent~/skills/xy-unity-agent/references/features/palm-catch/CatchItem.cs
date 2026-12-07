using UnityEngine;

namespace XY.UxrGestures
{
    public sealed class CatchItem : MonoBehaviour
    {
        public bool Busy { get; private set; }
        private PalmCatch owner;
        private Collider shape;
        private Rigidbody body;
        private Transform catcher;
        private Vector3 fullScale;
        private bool caught;
        private float remaining, spawnY;

        internal void Bind(PalmCatch controller)
        {
            owner = controller;
            fullScale = transform.localScale;
            if (!TryGetComponent(out body)) body = gameObject.AddComponent<Rigidbody>();
            if (!TryGetComponent(out shape)) shape = gameObject.AddComponent<SphereCollider>();
            body.isKinematic = true;
            body.useGravity = false;
            shape.isTrigger = true;
            gameObject.SetActive(false);
        }
        internal void Spawn(Vector3 position)
        {
            spawnY = position.y;
            Busy = true; caught = false; catcher = null;
            transform.localScale = fullScale;
            transform.SetPositionAndRotation(position, Random.rotation);
            body.position = position;
            body.rotation = transform.rotation;
            shape.enabled = true;
            gameObject.SetActive(true);
        }
        private void FixedUpdate()
        {
            if (!Busy || owner == null) return;
            if (caught)
            {
                remaining -= Time.fixedDeltaTime;
                if (remaining <= 0 || catcher == null || !catcher.gameObject.activeInHierarchy) Recycle();
                else body.MovePosition(catcher.position);
                return;
            }
            float step = Mathf.Max(.01f, owner.fallSpeed) * Time.fixedDeltaTime;
            var pos = body.position;
            if (Physics.Raycast(pos, Vector3.down, out var hit, step, Physics.AllLayers, QueryTriggerInteraction.Ignore)
                && owner.IsFloor(hit.collider)) { Miss(); return; }
            var destination = pos + Vector3.down * step;
            if (owner.maxDropDistance > 0f && spawnY - destination.y >= owner.maxDropDistance)
            {
                Miss();
                return;
            }
            body.MovePosition(destination);
            body.MoveRotation(Quaternion.AngleAxis(180f * Time.fixedDeltaTime, Vector3.up) * body.rotation);
        }
        private void OnTriggerEnter(Collider other)
        {
            if (!Busy || caught || owner == null || !isActiveAndEnabled) return;
            if (owner.IsPalm(other))
            {
                caught = true;
                catcher = other.transform;
                remaining = owner.catchDisplaySeconds;
                shape.enabled = false;
                transform.localScale = fullScale * .5f;
                body.position = catcher.position;
                owner.Report(gameObject, true);
            }
            else if (owner.IsFloor(other)) Miss();
        }
        private void Miss()
        {
            Recycle();
            owner.Report(gameObject, false);
        }
        private void Recycle()
        {
            Busy = false;
            shape.enabled = false;
            gameObject.SetActive(false);
        }
    }
}
