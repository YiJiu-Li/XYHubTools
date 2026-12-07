using System.Collections.Generic;
using UnityEngine;

namespace XY.UxrGestures
{
    [DisallowMultipleComponent]
    public sealed class FingerProbe : MonoBehaviour
    {
        private readonly HashSet<FingerButton> touched = new HashSet<FingerButton>();
        private void OnTriggerEnter(Collider other) => Touch(other);
        private void OnTriggerStay(Collider other) => Touch(other);
        private void Touch(Collider other)
        {
            if (!isActiveAndEnabled || !other.TryGetComponent(out FingerButton button) || !button.isActiveAndEnabled) return;
            touched.Add(button);
            button.Touch(this);
        }
        private void OnTriggerExit(Collider other)
        {
            if (other.TryGetComponent(out FingerButton button) && touched.Remove(button)) button.Release(this);
        }
        private void OnDisable()
        {
            var contacts = new List<FingerButton>(touched);
            touched.Clear();
            foreach (var button in contacts) if (button != null) button.Release(this);
        }
    }
}
