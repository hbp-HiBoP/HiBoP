using UnityEngine;
using UnityEngine.UI;

namespace HBP.UI.Toolbar
{
    public sealed class HideErasedFacesToggle : Tool
    {
        [SerializeField] private Toggle m_Toggle;

        public override void Initialize()
        {
            m_Toggle.onValueChanged.AddListener(value =>
            {
                if (!ListenerLock && SelectedScene != null && SelectedScene.TriangleEraser.IsEnabled)
                    SelectedScene.TriangleEraser.HideErasedFaces = value;
            });
        }

        public override void DefaultState()
        {
            m_Toggle.SetIsOnWithoutNotify(false);
            m_Toggle.interactable = false;
        }

        public override void UpdateInteractable() => m_Toggle.interactable = SelectedScene.TriangleEraser.HasEditableSurface;

        public override void UpdateStatus() => m_Toggle.SetIsOnWithoutNotify(SelectedScene.TriangleEraser.HideErasedFaces);
    }
}
