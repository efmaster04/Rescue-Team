using UnityEngine;
using UnityEngine.Rendering;

namespace RescueHazards
{
    // Yalnız görsel: her kamera çizilmeden önce, o kameranın izlediği oyuncuyu FireParticle shader'ına yazar.
    // İzlenen oyuncu kameranın kendi OrbitCamera'sından okunur; ekran bölünse ya da ağda başka oyuncular olsa da karışmaz.
    // OrbitCamera'sı olmayan kamerada yalnız yakınlık saydamlığı çalışır.
    public static class FireViewFade
    {
        private const float StandingHeight = 1.5f, CrouchingHeight = 1.1f; // kaskla birlikte
        private static readonly int FocusId = Shader.PropertyToID("_RescueFireFocus");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            Shader.SetGlobalVector(FocusId, Vector4.zero);
        }

        // Parçacığı kuran her görünüm çağırır; ikinci çağrı zararsızdır
        public static void Hook()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        }

        private static void OnBeginCamera(ScriptableRenderContext context, Camera camera)
        {
            Vector4 focus = Vector4.zero;
            if (camera.TryGetComponent(out OrbitCamera orbit) && orbit.target != null)
            {
                focus = orbit.target.position;
                float crouch = orbit.target.TryGetComponent(out ThirdPersonPlayer player) ? player.CrouchAmount : 0f;
                focus.w = Mathf.Lerp(StandingHeight, CrouchingHeight, crouch);
            }
            Shader.SetGlobalVector(FocusId, focus);
        }
    }
}
