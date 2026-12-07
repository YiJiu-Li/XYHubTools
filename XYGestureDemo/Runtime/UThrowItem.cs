#if UNITY_EDITOR
using System;
using UnityEngine;

namespace XY.GestureDemo.HandThrow
{
    /// <summary>
    /// 抛掷物组件。挂在可被手掌抛出的物体上，通过 Action 回调通知各阶段事件。
    /// 模式参考 UBtnItem，由 UThrowManager 在状态切换时调用 OnXxx 方法。
    /// </summary>
    public class UThrowItem : MonoBehaviour
    {
        /// <summary>吸附到手掌并完成持物时触发。</summary>
        public Action<GameObject> grabAction;

        /// <summary>挥手抛出瞬间触发。</summary>
        public Action<GameObject> throwAction;

        /// <summary>首次碰到地面时触发。</summary>
        public Action<GameObject> landAction;

        /// <summary>回收动画结束回到手上或原位时触发。</summary>
        public Action<GameObject> returnAction;

        /// <summary>地面物体名称，用于落地碰撞判定（沿父节点向上查找）。</summary>
        public string groundName = "Ground";

        /// <summary>由 UThrowManager 在吸附完成时调用。</summary>
        public void OnGrab() => grabAction?.Invoke(gameObject);

        /// <summary>由 UThrowManager 在抛出瞬间调用。</summary>
        public void OnThrow() => throwAction?.Invoke(gameObject);

        /// <summary>由 UThrowManager 在首次落地时调用。</summary>
        public void OnLand() => landAction?.Invoke(gameObject);

        /// <summary>由 UThrowManager 在回收完成时调用。</summary>
        public void OnReturn() => returnAction?.Invoke(gameObject);
    }
}

#endif
