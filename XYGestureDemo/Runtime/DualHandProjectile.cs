#if UNITY_EDITOR
using System;
using UnityEngine;

namespace XY.GestureDemo.DualHandShooting
{
    /// <summary>
    /// 单发弹体。控制器负责生成并注入参数；本组件只处理飞行、目标层命中、
    /// 接触点回调和超时回收。弹体自身碰撞体在运行时统一设为 Trigger，
    /// 因此会实际穿过非目标实体（包括非 Trigger 的墙和其他弹体），
    /// 只对目标层回调。每个弹体最多回调一次命中。
    /// 兼容 kinematic 与 dynamic Rigidbody：前者用 MovePosition，后者写 velocity；
    /// 不会给 kinematic 刚体写 velocity/angularVelocity。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DualHandProjectile : MonoBehaviour
    {
        private DualHandSide hand;
        private Vector3 direction = Vector3.forward;
        private float speed;
        private float lifetime;
        private LayerMask targetLayers;
        private Action<DualHandProjectile, Collider, Vector3, Vector3> hitCallback;
        private Action<DualHandProjectile> expiredCallback;
        private Rigidbody body;
        private bool launched;
        private bool finished;

        public DualHandSide Hand => hand;

        internal void Launch(
            DualHandSide side,
            Vector3 aimDirection,
            float moveSpeed,
            float maxLifetime,
            LayerMask layerMask,
            Action<DualHandProjectile, Collider, Vector3, Vector3> onHit,
            Action<DualHandProjectile> onExpired)
        {
            hand = side;
            direction = aimDirection.sqrMagnitude > 0.000001f
                ? aimDirection.normalized
                : transform.forward;
            speed = Mathf.Max(0.1f, moveSpeed);
            lifetime = Mathf.Max(0.1f, maxLifetime);
            targetLayers = layerMask;
            hitCallback = onHit;
            expiredCallback = onExpired;
            launched = true;
            finished = false;

            ConfigurePhysics();
            transform.rotation = Quaternion.LookRotation(direction, Vector3.up);
            if (body != null && !body.isKinematic)
            {
                body.velocity = direction * speed;
                body.angularVelocity = Vector3.zero;
            }
        }

        /// <summary>点位退出或关闭时立即回收，不触发命中/超时回调。</summary>
        public void Abort()
        {
            finished = true;
            if (body != null && !body.isKinematic)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        private void ConfigurePhysics()
        {
            if (!TryGetComponent(out body))
                body = gameObject.AddComponent<Rigidbody>();

            body.useGravity = false;
            body.detectCollisions = true;
            if (body.isKinematic)
            {
                // kinematic 刚体不支持 velocity/angularVelocity，统一用 MovePosition 推进。
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            }
            else
            {
                body.constraints |= RigidbodyConstraints.FreezeRotation;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            }

            Collider[] colliders = GetComponentsInChildren<Collider>(true);
            if (colliders.Length == 0)
            {
                var sphere = gameObject.AddComponent<SphereCollider>();
                Vector3 scale = transform.lossyScale;
                float maxScale = Mathf.Max(0.001f, Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
                sphere.radius = 0.35f / maxScale;
                colliders = new Collider[] { sphere };
            }

            // Trigger 碰撞体不产生物理阻挡，保证穿过非目标实体墙和其他弹体；
            // 目标层命中仍由 OnTriggerEnter 判定。
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null)
                    colliders[i].isTrigger = true;
            }
        }

        private void FixedUpdate()
        {
            if (!launched || finished)
                return;

            if (body == null)
            {
                transform.position += direction * (speed * Time.fixedDeltaTime);
                return;
            }

            if (body.isKinematic)
                body.MovePosition(body.position + direction * (speed * Time.fixedDeltaTime));
            else
                body.velocity = direction * speed;
        }

        private void Update()
        {
            if (!launched || finished)
                return;

            lifetime -= Time.deltaTime;
            if (lifetime > 0f)
                return;

            Finish(null, Vector3.zero, Vector3.zero);
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!launched || finished || collision.collider == null)
                return;
            if (collision.collider.GetComponentInParent<DualHandProjectile>() != null)
                return;
            if (!IsTargetLayer(collision.collider.gameObject.layer))
                return;

            ContactPoint contact = collision.contactCount > 0
                ? collision.GetContact(0)
                : default;
            Vector3 point = collision.contactCount > 0 ? contact.point : transform.position;
            Vector3 normal = collision.contactCount > 0 ? contact.normal : -direction;
            Finish(collision.collider, point, normal);
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!launched || finished || other == null)
                return;
            if (other.GetComponentInParent<DualHandProjectile>() != null)
                return;
            if (!IsTargetLayer(other.gameObject.layer))
                return;

            Vector3 point = other.ClosestPoint(transform.position);
            Vector3 normal = (transform.position - point).sqrMagnitude > 0.000001f
                ? (transform.position - point).normalized
                : -direction;
            Finish(other, point, normal);
        }

        private bool IsTargetLayer(int layer)
        {
            return (targetLayers.value & (1 << layer)) != 0;
        }

        private void Finish(Collider other, Vector3 point, Vector3 normal)
        {
            if (finished)
                return;
            finished = true;

            if (body != null && !body.isKinematic)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }

            if (other != null)
            {
                hitCallback?.Invoke(this, other, point, normal);
            }
            else
            {
                expiredCallback?.Invoke(this);
            }

            Destroy(gameObject);
        }
    }
}

#endif
