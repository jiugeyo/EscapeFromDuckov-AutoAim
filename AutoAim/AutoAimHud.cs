using UnityEngine;

namespace AutoAim
{
    /// <summary>
    /// 轻量绘制入口。所有叠加层关闭且设置面板未打开时会被禁用，
    /// 避免 Unity 每帧/每事件调用 OnGUI。
    /// </summary>
    public sealed class AutoAimHud : MonoBehaviour
    {
        private ModBehaviour _owner;

        public void Initialize(ModBehaviour owner)
        {
            _owner = owner;
            enabled = false;
        }

        private void OnGUI()
        {
            if (_owner != null)
            {
                _owner.DrawHudGui();
            }
        }
    }
}
