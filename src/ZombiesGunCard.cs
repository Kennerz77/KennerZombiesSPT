using System;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using UnityEngine;
using UnityEngine.UI;

namespace KennerZombies
{
    /// <summary>
    /// A gun's inventory picture on a menu card (the WEAPONS window), as the box gives it. Asked for only once the card is
    /// scrolled into view: with a big gun mod there can be a hundred, and each is a model to load and photograph.
    /// </summary>
    internal class ZombiesGunCard : MonoBehaviour
    {
        private BoxGuns.Gun _gun;
        private RectTransform _view, _self;
        private Image _image;
        private ItemIcon _icon;
        private bool _asked;
        private static readonly Vector3[] Mine = new Vector3[4], Views = new Vector3[4];

        public void Init(BoxGuns.Gun gun, RectTransform view, Image image)
        {
            _gun = gun;
            _view = view;
            _self = (RectTransform)transform;
            _image = image;
            _image.enabled = false;
            _image.preserveAspect = true;
        }

        private void Update()
        {
            if (!_asked)
            {
                _self.GetWorldCorners(Mine);
                _view.GetWorldCorners(Views);
                if (Mine[1].y < Views[0].y || Mine[0].y > Views[1].y)
                    return;
                _asked = true;
                try
                {
                    Item item = BoxGuns.BuildItem(_gun);
                    _icon = item != null ? ItemViewFactory.LoadItemIcon(item) : null;
                }
                catch (Exception e)
                {
                    ZombiesDebug.Log($"Weapons window: no picture of {_gun.Name} ({e.Message})");
                }
            }
            // Photographed a moment later; a newer picture can follow
            if (_icon?.Sprite != null && _image.sprite != _icon.Sprite)
            {
                _image.sprite = _icon.Sprite;
                _image.enabled = true;
            }
        }
    }
}
