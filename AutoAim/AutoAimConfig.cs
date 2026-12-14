using System;
using UnityEngine;

namespace AutoAim
{
    /// <summary>
    /// 持久化到 Application.persistentDataPath/AutoAimConfig.json 的设置。
    /// </summary>
    [Serializable]
    public sealed class AutoAimConfig
    {
        public const int CurrentVersion = 2;

        public int configVersion = CurrentVersion;
        public bool enabled = true;
        public float rangePercent = 8f;
        public float maxDistance = 60f;
        public bool adsOnly = false;
        /// <summary>0 = 自动(鼠标最近部位)，1 = 头部，2 = 躯干。</summary>
        public int aimPart = 0;
        public bool leadTargets = false;
        public bool showRangeCircle = true;
        public bool showTargetMarker = true;
        public bool showDebugLine = false;
        public bool showDebugStats = false;
        public int panelKey = (int)KeyCode.F8;
        public int toggleKey = (int)KeyCode.F9;

        public void Clamp()
        {
            configVersion = CurrentVersion;

            if (float.IsNaN(rangePercent) || float.IsInfinity(rangePercent)) rangePercent = 8f;
            rangePercent = Mathf.Clamp(rangePercent, 0.5f, 30f);
            if (float.IsNaN(maxDistance) || float.IsInfinity(maxDistance)) maxDistance = 60f;
            maxDistance = Mathf.Clamp(maxDistance, 0f, 500f);
            if (aimPart < 0 || aimPart > 2) aimPart = 0;

            panelKey = NormalizeKey(panelKey, (int)KeyCode.F8);
            toggleKey = NormalizeKey(toggleKey, (int)KeyCode.F9);
            if (panelKey == toggleKey)
            {
                toggleKey = panelKey == (int)KeyCode.F9 ? (int)KeyCode.F8 : (int)KeyCode.F9;
                if (panelKey == toggleKey) toggleKey = (int)KeyCode.F9;
            }
        }

        public static bool IsBindableKey(int value)
        {
            if (value == (int)KeyCode.None || value == (int)KeyCode.Escape) return false;
            if (!Enum.IsDefined(typeof(KeyCode), value)) return false;
            KeyCode key = (KeyCode)value;
            if (key >= KeyCode.Mouse0 && key <= KeyCode.Mouse6) return false;
            return true;
        }

        private static int NormalizeKey(int value, int fallback)
        {
            return IsBindableKey(value) ? value : fallback;
        }
    }
}
