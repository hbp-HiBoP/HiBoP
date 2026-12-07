using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HBP.Quest
{
    public sealed class QuestToolbarHandle : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, IInitializePotentialDragHandler, IDragHandler
    {
        [SerializeField] private QuestWindow window;
        [SerializeField] private QuestWindowFollower follower;
        [SerializeField] private Image grip;
        private readonly HashSet<int> hovering = new();
        private QuestPointerEventData owner;
        private Vector3 grabOffset, startPlacement;
        private bool moved;

        public void OnPointerEnter(PointerEventData data)
        {
            hovering.Add(data.pointerId);
            RefreshFeedback();
        }

        public void OnPointerExit(PointerEventData data)
        {
            hovering.Remove(data.pointerId);
            RefreshFeedback();
        }

        public void OnPointerDown(PointerEventData data)
        {
            if (owner != null || window.IsManipulated || !window.IsOpen || data is not QuestPointerEventData pointer) return;
            owner = pointer;
            startPlacement = follower.FollowingPlacement;
            Vector3 hit = pointer.Ray.GetPoint(data.pointerPressRaycast.distance);
            grabOffset = Quaternion.Inverse(window.transform.rotation) * (hit - window.transform.position);
            window.SetManipulated(true);
            RefreshFeedback();
        }

        public void OnInitializePotentialDrag(PointerEventData data) => data.useDragThreshold = false;

        public void OnDrag(PointerEventData data)
        {
            if (!ReferenceEquals(data, owner) || owner == null) return;
            Ray ray = follower.ToRailRay(owner.Ray);
            var origin = new Vector2(ray.origin.x, ray.origin.z);
            var direction = new Vector2(ray.direction.x, ray.direction.z);
            float horizontalSpeed = direction.magnitude;
            if (horizontalSpeed < .0001f) return;
            direction /= horizontalSpeed;
            float closest = -Vector2.Dot(origin, direction);
            float axisDistance = (origin + closest * direction).magnitude;
            Vector3 currentGrab = window.transform.position + window.transform.rotation * grabOffset;
            float previousDepth = Vector3.Dot(currentGrab - owner.Ray.origin, owner.Ray.direction) * horizontalSpeed;
            float radius = window.Placement.z;
            float height = follower.FollowingPlacement.y;
            float angle = 0;
            // At a given height the grabbed point sweeps a circle of its own. Its radius and
            // vertical offset change slightly as the panel tilts, so refine the height at the hit.
            for (int i = 0; i < 8; i++)
            {
                Vector3 offset = follower.RailFacing(new Vector3(0, height, radius)) * grabOffset;
                var radial = new Vector2(offset.x, radius + offset.z);
                float halfChord = Mathf.Sqrt(Mathf.Max(0, radial.sqrMagnitude - axisDistance * axisDistance));
                float near = closest - halfChord;
                float travel = near >= 0 && previousDepth < closest ? near : closest + halfChord;
                Vector3 hit = ray.GetPoint(Mathf.Max(0, travel) / horizontalSpeed);
                angle = Mathf.DeltaAngle(Mathf.Atan2(radial.x, radial.y) * Mathf.Rad2Deg, Mathf.Atan2(hit.x, hit.z) * Mathf.Rad2Deg);
                float nextHeight = Mathf.Clamp(hit.y - offset.y, window.Placement.y - .5f, window.Placement.y + .5f);
                float change = Mathf.Abs(nextHeight - height);
                height = nextHeight;
                if (change < .00001f) break;
            }

            Vector3 placement = Quaternion.AngleAxis(Mathf.Clamp(angle, -50, 50), Vector3.up) * Vector3.forward * radius;
            placement.y = height;
            if (!moved && Vector3.Distance(startPlacement, placement) < .01f) return;
            moved = true;
            follower.SetRailPlacement(placement);
            // The UI raycast took place before the toolbar moved this frame.
            Vector3 grab = window.transform.position + window.transform.rotation * grabOffset;
            float depth = Vector3.Dot(grab - owner.Ray.origin, owner.Ray.direction);
            if (depth >= 0 && (owner.Ray.GetPoint(depth) - grab).sqrMagnitude < .000001f)
                owner.DragFeedbackDistance = depth;
        }

        public void OnPointerUp(PointerEventData data)
        {
            if (owner != null && ReferenceEquals(data, owner)) End(owner.Cancelled);
        }

        internal void CancelDrag() => End(true);

        private void End(bool cancelled)
        {
            if (owner == null) return;
            if (cancelled && moved) follower.SetRailPlacement(startPlacement);
            owner = null;
            moved = false;
            window.SetManipulated(false);
            RefreshFeedback();
        }

        private void RefreshFeedback()
        {
            grip.canvasRenderer.SetAlpha(hovering.Count > 0 || owner != null ? 1f : .65f);
        }

        private void OnEnable() => RefreshFeedback();

        private void OnDisable()
        {
            hovering.Clear();
            CancelDrag();
        }
    }
}
