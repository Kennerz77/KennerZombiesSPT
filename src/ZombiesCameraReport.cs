using System.Collections;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace KennerZombies
{
    /// <summary>
    /// Debug only ("Detailed log"): once per match, 10 s after the player is in, what the raid camera's anti-aliasing is
    /// really doing. Kino's still view blinks on thin bright edges under TAA High while Customs stays steady (user,
    /// 2026-12-07, two videos); its edges look stair-stepped as if TAA never blends. Logs the camera, its post-processing
    /// layer and TAA settings, whether the history keeps (its jitter and moveSpeed, which EFT's TAA shader takes from the
    /// camera's velocity), the camera's velocity over a second standing still, depth/motion-vector modes, and every image
    /// effect on the camera with its state.
    /// </summary>
    internal class ZombiesCameraReport : MonoBehaviour
    {
        private bool _done, _running;

        private void Update()
        {
            if (!ZombiesMatch.Active || !ZombiesMatch.LoadedIn)
            {
                _done = false;
                return;
            }
            if (_done || _running || !ZombiesDebug.On)
                return;
            _running = true;
            StartCoroutine(Report());
        }

        private IEnumerator Report()
        {
            yield return new WaitForSeconds(10f);
            _running = false;
            _done = true;
            Camera cam = Camera.main;
            if (cam == null)
            {
                ZombiesDebug.Log("camera report: no main camera");
                yield break;
            }
            float maxSpeed = 0f, sum = 0f;
            Vector3 start = cam.transform.position;
            for (int i = 0; i < 60; i++)
            {
                float v = cam.velocity.magnitude;
                maxSpeed = Mathf.Max(maxSpeed, v);
                sum += v;
                yield return null;
            }
            var sb = new StringBuilder();
            sb.Append($"camera report: {cam.name} path {cam.actualRenderingPath} hdr {cam.allowHDR} depth {cam.depthTextureMode} msaa {cam.allowMSAA} ");
            sb.Append($"size {cam.pixelWidth}x{cam.pixelHeight}; velocity over 60 frames avg {sum / 60f:0.###} max {maxSpeed:0.###} m/s, moved {(cam.transform.position - start).magnitude:0.###} m");
            var layerType = AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.PostProcessLayer");
            var layer = layerType == null ? null : cam.GetComponent(layerType) as Behaviour;
            if (layer != null)
            {
                var t = Traverse.Create(layer);
                object taa = t.Field("temporalAntialiasing").GetValue();
                var tt = Traverse.Create(taa);
                sb.Append($"\n  PostProcessLayer on {layer.enabled}, mode {t.Field("antialiasingMode").GetValue()}, resources {(t.Field("m_Resources").GetValue() as Object)?.name ?? "none"}, stopNaN {t.Field("stopNaNPropagation").GetValue()}, finalBlit {t.Field("finalBlitToCameraTarget").GetValue()}");
                sb.Append($"\n  TAA jitterSpread {tt.Field("jitterSpread").GetValue()} sharpness {tt.Field("sharpness").GetValue()} stationary {tt.Field("stationaryBlending").GetValue()} motion {tt.Field("motionBlending").GetValue()} moveSpeed {tt.Field("moveSpeed").GetValue()} jitter {tt.Property("jitter").GetValue()} sampleIndex {tt.Property("sampleIndex").GetValue()} resetHistory {tt.Field("m_ResetHistory").GetValue()}");
            }
            else
                sb.Append("\n  no PostProcessLayer");
            var ssaa = AccessTools.TypeByName("SSAA");
            if (ssaa != null)
                sb.Append($"\n  SSAA.UseJitter {Traverse.Create(ssaa).Property("UseJitter").GetValue() ?? Traverse.Create(ssaa).Field("UseJitter").GetValue()}");
            sb.Append("\n  effects: " + string.Join(", ", cam.GetComponents<Behaviour>().Select(b => $"{b.GetType().Name}{(b.enabled ? "" : " (off)")}")));
            ZombiesPlugin.Log.LogInfo("[debug] " + sb);
        }
    }
}
