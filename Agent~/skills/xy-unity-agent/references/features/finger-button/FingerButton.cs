using System;
using System.Collections.Generic;
using UnityEngine;

namespace XY.UxrGestures
{
    [DisallowMultipleComponent]
    public sealed class FingerButton : MonoBehaviour
    {
        public event Action Entered, Clicked, Exited;
        private readonly HashSet<FingerProbe> contacts = new HashSet<FingerProbe>();
        private Transform top, bottom, cap;
        private Vector3 restScale;
        private bool clicked;

        public void ConfigurePress(Transform start, Transform end, Transform movingCap)
        {
            if ((start == null) != (end == null))
                throw new ArgumentException("Provide both press endpoints, or neither for a touch button.");
            ResetPress();
            top = start; bottom = end; cap = movingCap;
            if (cap != null) restScale = cap.localScale;
        }

        internal void Touch(FingerProbe finger)
        {
            if (contacts.Add(finger) && contacts.Count == 1) Entered?.Invoke();
            if (!isActiveAndEnabled || !contacts.Contains(finger) || clicked) return;
            UpdateDepth();
        }

        private void UpdateDepth()
        {
            float depth = 1f;
            if (top != null && bottom != null)
            {
                var axis = bottom.position - top.position;
                if (axis.sqrMagnitude < .000001f) return;
                depth = 0f;
                foreach (var contact in contacts)
                {
                    float projection = Vector3.Dot(contact.transform.position - top.position, axis) / axis.sqrMagnitude;
                    depth = Mathf.Max(depth, Mathf.Clamp01(projection));
                }
                if (cap != null) cap.localScale = new Vector3(restScale.x, restScale.y * Mathf.Max(.1f, 1f-depth), restScale.z);
            }
            if (depth >= .8f)
            {
                clicked = true;
                Clicked?.Invoke();
            }
        }

        internal void Release(FingerProbe finger)
        {
            if (!contacts.Remove(finger)) return;
            if (contacts.Count == 0) EndContact();
            else if (!clicked) UpdateDepth();
        }
        private void ResetPress()
        {
            clicked = false;
            if (cap != null) cap.localScale = restScale;
        }
        private void EndContact() { ResetPress(); Exited?.Invoke(); }
        private void OnDisable()
        {
            bool hadContacts = contacts.Count > 0;
            contacts.Clear();
            if (hadContacts) EndContact();
        }
    }
}
