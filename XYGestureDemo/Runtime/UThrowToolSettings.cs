#if UNITY_EDITOR
using System;
using UnityEngine;

namespace XY.GestureDemo.HandThrow
{
    /// <summary>
    /// UThrowManager 的轻量配置，给外部“一次性接入”使用。
    /// </summary>
    [Serializable]
    public struct UThrowToolSettings
    {
        // 是否播放缩小飞向手掌动画；false 时直接缩小并出现在手掌中。
        public bool? enableShrinkToHand;
        // 是否必须检测到张开的掌心后，目标才允许显示到手上。
        public bool? requireOpenPalmToGrab;
        // 持有时是否让目标朝向相机；false 时保持绑定目标的初始旋转。
        public bool? alignHeldRotationToCamera;
        // 吸附后的目标缩放比例。
        public float? holdScale;
        // 飞向手上的动画时长。
        public float? moveToHandDuration;
        // 物体出现在手中后，允许识别抛出动作前的最短等待时间。
        public float? minimumHoldDuration;
        // 手掌偏移量（决定目标在手上的漂浮位置）。
        public Vector3? handOffset;
        // 是否启用首次落地回弹。
        public bool? enableBounce;
        // 抛出完成后是否回收还原。
        public bool? returnAfterFinish;
        // 不回收模式下，首次落地后保留滚动效果的时长。
        public float? nonReturnLandDuration;
        // 挥手位移采样窗口。
        public float? throwSampleTime;
        // 采样窗口内触发抛出的最小位移。
        public float? throwMinDistance;
        // 抛出方向与相机前方的最小点积。
        public float? throwMinForwardDot;
        // 挥手距离换算为抛出速度的倍率。
        public float? throwPower;
        // 成功抛出后的最低初速度。
        public float? minimumThrowSpeed;

        public static UThrowToolSettings GripAndThrow => new UThrowToolSettings
        {
            enableShrinkToHand = false,
            requireOpenPalmToGrab = false,
            alignHeldRotationToCamera = false,
            holdScale = 1f,
            moveToHandDuration = 0.35f,
            minimumHoldDuration = 0.5f,
            handOffset = Vector3.zero,
            enableBounce = false,
            returnAfterFinish = false,
            nonReturnLandDuration = 0.6f,
            throwSampleTime = 0.15f,
            throwMinDistance = 0.1f,
            throwMinForwardDot = 0.25f,
            throwPower = 3.5f,
            minimumThrowSpeed = 1.8f,
        };

        public static UThrowToolSettings Default => new UThrowToolSettings();
    }
}

#endif
