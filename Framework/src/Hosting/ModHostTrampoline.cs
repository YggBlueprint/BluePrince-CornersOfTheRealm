using System;
using UnityEngine;

namespace BluePrinceFramework.Hosting
{
    /// <summary>
    /// Bare IL2CPP MonoBehaviour trampoline for <see cref="ModHostController"/>.
    /// Holds zero managed fields, lambdas, or local functions so Il2CppInterop never emits
    /// unsafe managed-signature methods onto an IL2CPP-registered Unity component.
    /// </summary>
    internal sealed class ModHostTrampoline : MonoBehaviour
    {
        public ModHostTrampoline(IntPtr ptr) : base(ptr) { }

        private void Update() => ModHostController.Instance.Update();
        private void LateUpdate() => ModHostController.Instance.LateUpdate();
        private void OnGUI() => ModHostController.Instance.OnGUI();
    }
}
