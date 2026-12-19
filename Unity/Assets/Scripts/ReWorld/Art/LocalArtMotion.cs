using UnityEngine;

namespace ReWorld.Art
{
    /// <summary>Visual-only, local animation. Enabling and pooling are owned by WP07.</summary>
    public sealed class LocalArtMotion : MonoBehaviour
    {
        public enum Motion { Hover, Ripple, Snow, Fish, Drop }
        public Motion motion;
        public Transform[] pieces;
        public Transform[] wings;
        private Vector3[] home;
        private Vector3[] scales;
        private float elapsed;

        private void OnEnable()
        {
            if (home == null)
            {
                home = new Vector3[pieces.Length]; scales = new Vector3[pieces.Length];
                for (int i=0;i<pieces.Length;i++) { home[i]=pieces[i].localPosition; scales[i]=pieces[i].localScale; }
            }
            elapsed = 0;
            for (int i=0;i<pieces.Length;i++) { pieces[i].localPosition=home[i]; pieces[i].localScale=scales[i]; }
        }

        private void Update()
        {
            elapsed += Time.deltaTime;
            for (int i=0;i<pieces.Length;i++)
            {
                float phase = elapsed * (1.15f + .13f*i) + i*.74f;
                switch (motion)
                {
                    case Motion.Hover:
                        pieces[i].localPosition = home[i]+new Vector3(Mathf.Cos(phase)*.20f,Mathf.Sin(phase*1.58f)*.085f,Mathf.Sin(phase)*.18f);
                        pieces[i].localRotation=Quaternion.Euler(0,phase*Mathf.Rad2Deg,9*Mathf.Sin(phase));
                        break;
                    case Motion.Ripple:
                        float size=.66f+.24f*Mathf.Sin(phase);
                        pieces[i].localScale = Vector3.Scale(scales[i],new Vector3(size,1,size));
                        break;
                    case Motion.Snow:
                        pieces[i].localPosition=home[i]+new Vector3(.09f*Mathf.Sin(phase),-.60f*Mathf.Repeat(phase*.23f,1f),.11f*Mathf.Cos(phase));
                        break;
                    case Motion.Fish:
                        pieces[i].localPosition=home[i]+new Vector3(.28f*Mathf.Cos(phase),.015f*Mathf.Sin(phase*2),.18f*Mathf.Sin(phase));
                        pieces[i].localRotation=Quaternion.Euler(0,phase*Mathf.Rad2Deg+90f,0);
                        break;
                    case Motion.Drop:
                        pieces[i].localPosition=home[i]+new Vector3(.021f*Mathf.Sin(phase),-.40f*Mathf.Repeat(phase*.81f,1f),-.13f*Mathf.Repeat(phase*.81f,1f));
                        break;
                }
            }
            for (int i=0;i<wings.Length;i++)
                wings[i].localRotation=Quaternion.Euler(0,0,(i%2==0?1:-1)*(18f+32f*Mathf.Sin(elapsed*16f+i/2)));
        }
    }
}
