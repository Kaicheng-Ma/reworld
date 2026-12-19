using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Profiling;

namespace ReWorld.Art
{
    /// <summary>Measures two prebuilt sample islands on device, outside the main game's scene.</summary>
    [RequireComponent(typeof(Camera))]
    public sealed class ArtPerformanceProbe : MonoBehaviour
    {
        public GameObject small;
        public GameObject large;
        private string headline="Art preview";
        private string measurement="Preparing samples";
        private Coroutine run;

        private void Start()
        {
            Application.targetFrameRate = 60;
            run=StartCoroutine(Benchmark());
        }

        private IEnumerator Benchmark()
        {
            yield return Measure(4);
            yield return Measure(10);
            run=null;
        }

        private IEnumerator Measure(int size)
        {
            Show(size);
            measurement="Measuring frame intervals";
            yield return new WaitForSecondsRealtime(2f);
            var samples=new List<float>(850);
            float start=Time.realtimeSinceStartup;
            while(Time.realtimeSinceStartup-start<12f)
            {
                yield return null;
                samples.Add(Time.unscaledDeltaTime*1000f);
            }
            float sum=0;
            foreach(float ms in samples) sum+=ms;
            samples.Sort();
            float fps=1000f*samples.Count/sum;
            float slow=samples[Mathf.Clamp(Mathf.CeilToInt(samples.Count*.95f)-1,0,samples.Count-1)];
            long mem=Profiler.GetTotalAllocatedMemoryLong()/1048576;
            measurement=FormattableString.Invariant($"{fps:F1} fps  ·  P95 {slow:F1} ms");
            Debug.Log(FormattableString.Invariant($"REWORLD WP06 DEVICE size={size} samples={samples.Count} fps={fps:F2} p95Ms={slow:F2} allocatedMiB={mem} api={SystemInfo.graphicsDeviceType}"));
        }

        private void Show(int size)
        {
            small.SetActive(size==4); large.SetActive(size==10);
            var target=new Vector3((size-1)*.5f,.32f,(size-1)*.5f);
            var camera=GetComponent<Camera>();
            camera.orthographicSize=size*(Screen.width>=Screen.height ? .69f : .89f);
            transform.position=target+new Vector3(1,.91f,-1.2f).normalized*17;
            transform.LookAt(target);
            headline=$"{size} × {size} island";
        }

        private void OnGUI()
        {
            int pad=Mathf.RoundToInt(Screen.width*.036f);
            int font=Mathf.Clamp(Screen.width/35,16,32);
            var label=new GUIStyle(GUI.skin.label) { fontSize=font, fontStyle=FontStyle.Bold };
            label.normal.textColor=new Color(.22f,.30f,.26f);
            GUI.Label(new Rect(pad,pad,Screen.width-pad*2,font*1.4f),headline,label);
            GUI.Label(new Rect(pad,pad+font*1.4f,Screen.width-pad*2,font*1.4f),measurement,label);
            if(run!=null) return;
            var button=new GUIStyle(GUI.skin.button){fontSize=font};
            var bounds=new Rect(pad,Screen.height-pad-font*2,Mathf.Max(85,Screen.width*.24f),font*2);
            if(GUI.Button(bounds,"4 × 4",button)){Show(4);measurement="";}
            bounds.x+=bounds.width+pad;
            if(GUI.Button(bounds,"10 × 10",button)){Show(10);measurement="";}
        }
    }
}
