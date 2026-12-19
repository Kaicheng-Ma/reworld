using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;

namespace ReWorld.World
{
    [RequireComponent(typeof(Camera))]
    public sealed class IslandCamera : MonoBehaviour
    {
        private static readonly Vector3 Direction=new Vector3(1,1,-1).normalized;
        private readonly List<RaycastResult> raycasts=new List<RaycastResult>();
        private Camera eye;
        private Vector3 target;
        private int worldSize;
        private Vector2 origin,last;
        private bool down,dragged,blocked,sawTouch;
        private float spread;
        public Action<Vector2Int> Tap;
        public Func<Vector2,bool> BlocksPointer;
        public float Zoom { get { return eye.orthographicSize; } }

        public void Configure(int side,int initialFrame = 4)
        {
            worldSize=side;
            eye=GetComponent<Camera>();
            eye.orthographic=true;
            // Place the starting view over the larger preview board from the first frame.
            eye.orthographicSize=3.15f*initialFrame/4f;
            float center=(initialFrame-1)*.5f;
            target=new Vector3(center,.16f,center);
            Follow();
        }

        private void OnEnable() => EnhancedTouchSupport.Enable();
        private void OnDisable()
        {
            EnhancedTouchSupport.Disable();
            down=false; spread=0; sawTouch=false;
        }

        public void Pan(Vector2 from,Vector2 to)
        {
            if(!Ground(from,out var a)||!Ground(to,out var b)) return;
            target+=a-b;
            Follow();
        }

        public void Dolly(float factor,Vector2 at)
        {
            if(eye==null) return;
            bool grounded=Ground(at,out var before);
            eye.orthographicSize=Mathf.Clamp(eye.orthographicSize*factor,1.5f,Mathf.Max(5.75f,worldSize*.74f));
            if(grounded&&Ground(at,out var after)) target+=before-after;
            Follow();
        }

        public bool TryTile(Vector2 screen,out Vector2Int tile)
        {
            tile=default;
            if(!Ground(screen,out var point)) return false;
            tile=new Vector2Int(Mathf.FloorToInt(point.x+.5f),Mathf.FloorToInt(point.z+.5f));
            return true;
        }

        private bool Ground(Vector2 screen,out Vector3 point)
        {
            point=default;
            if(eye==null) return false;
            Ray ray=eye.ScreenPointToRay(screen);
            if(!new Plane(Vector3.up,Vector3.zero).Raycast(ray,out float distance)) return false;
            point=ray.GetPoint(distance);
            return true;
        }

        private void Follow()
        {
            target.x=Mathf.Clamp(target.x,-1f,worldSize);
            target.z=Mathf.Clamp(target.z,-1f,worldSize);
            transform.position=target+Direction*17f;
            transform.LookAt(target);
        }

        private bool Blocked(Vector2 screen)
        {
            // The builder may reserve part of the screen for its tool rail and safe area.
            if(!eye.pixelRect.Contains(screen) || BlocksPointer?.Invoke(screen)==true) return true;
            if(EventSystem.current==null) return false;
            raycasts.Clear();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) {position=screen},raycasts);
            return raycasts.Count>0;
        }

        private void Begin(Vector2 screen)
        {
            origin=last=screen; blocked=Blocked(screen); dragged=false; down=true;
        }

        private void Pointer(Vector2 screen,bool released,bool cancelled=false)
        {
            if(!down) Begin(screen);
            float slack=Mathf.Clamp(Screen.height*.012f,8f,20f);
            if((screen-origin).sqrMagnitude>slack*slack) dragged=true;
            if(!blocked && dragged && !released) Pan(last,screen);
            if(released)
            {
                if(!cancelled && !blocked && !dragged && !Blocked(screen) && TryTile(screen,out var tile)) Tap?.Invoke(tile);
                down=false;
            }
            last=screen;
        }

        private void Update()
        {
            if(eye==null || !eye.enabled) return;
            var touches=Touch.activeTouches;
            if(touches.Count>=2)
            {
                sawTouch=true;
                var a=touches[0].screenPosition; var b=touches[1].screenPosition;
                float current=(a-b).magnitude;
                var center=(a+b)*.5f;
                // Once either finger reaches the tool rail, the pinch stays blocked until release.
                blocked=(down && blocked)||Blocked(a)||Blocked(b);
                if(spread>0 && current>2 && !blocked) { Pan(last,center); Dolly(spread/current,center); }
                down=true;dragged=true;spread=current;last=center;
                return;
            }
            if(touches.Count==1)
            {
                sawTouch=true;
                var finger=touches[0];
                Vector2 position=finger.screenPosition;
                if(spread>0){spread=0;last=position;}
                if(finger.phase==UnityEngine.InputSystem.TouchPhase.Began && !down)Begin(position);
                else Pointer(position,finger.phase==UnityEngine.InputSystem.TouchPhase.Ended ||
                    finger.phase==UnityEngine.InputSystem.TouchPhase.Canceled,finger.phase==UnityEngine.InputSystem.TouchPhase.Canceled);
                return;
            }

            if(sawTouch) {sawTouch=false; down=false; spread=0; return;}
            var mouse=Mouse.current;
            if(mouse==null) return;
            Vector2 cursor=mouse.position.ReadValue();
            if(mouse.leftButton.wasPressedThisFrame) Begin(cursor);
            if(down) Pointer(cursor,mouse.leftButton.wasReleasedThisFrame || !mouse.leftButton.isPressed);
            float scroll=mouse.scroll.ReadValue().y;
            if(Mathf.Abs(scroll)>.001f && !Blocked(cursor)) Dolly(Mathf.Exp(-Mathf.Sign(scroll)*.11f),cursor);
        }
    }
}
