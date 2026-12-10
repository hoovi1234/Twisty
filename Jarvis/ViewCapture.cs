using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Twisty.Jarvis;

/// <summary>
/// One picture of what the player sees, for Jarvis's vision. An extra mono camera takes the head camera's place for a
/// single off-screen frame (the headset never shows it), the frame is read back from the GPU without stalling and is
/// JPEG-encoded on a worker thread. Everything the player can see is in it, except Jarvis's own caption.
/// </summary>
internal sealed class ViewCapture
{
    internal sealed class Shot
    {
        public bool Done;
        public byte[]? Jpeg;
        public string? Error;
    }

    private const int Width = 1024, Height = 768;
    private const float VerticalFov = 80f;   // about what a Quest-class headset shows
    private const int Quality = 75, LowQuality = 50, LargeBytes = 150_000;
    /// <summary>A capture takes a few frames; one still unfinished after this long is given up on.</summary>
    public const float TimeoutSeconds = 5f;

    private readonly Action<bool> _hideOwnUi;
    private Camera? _camera;
    private RenderTexture? _texture;
    private Shot? _pending;
    private float _startedAt;

    public ViewCapture(Action<bool> hideOwnUi) => _hideOwnUi = hideOwnUi;

    /// <summary>Starts a capture (or returns the one under way). The picture is ready a few frames later.</summary>
    public Shot Take()
    {
        if (_pending != null && !_pending.Done && Time.unscaledTime - _startedAt < TimeoutSeconds)
            return _pending;
        _pending = new Shot();
        _startedAt = Time.unscaledTime;
        // Not one of Jarvis's own coroutines: a new question stops those, which must not strand the camera half way.
        Plugin.Instance.StartCoroutine(Run(_pending));
        return _pending;
    }

    public void Destroy()
    {
        if (_camera != null)
            UnityEngine.Object.Destroy(_camera.gameObject);
        if (_texture != null)
            UnityEngine.Object.Destroy(_texture);
    }

    private IEnumerator Run(Shot shot)
    {
        yield return null;   // start on a fresh frame whoever asked (the desktop window asks after rendering)
        if (!Begin(shot))
            yield break;
        yield return new WaitForEndOfFrame();
        End();

        AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(_texture, 0, TextureFormat.RGBA32);
        while (!request.done)
            yield return null;
        if (request.hasError)
        {
            Fail(shot, "the GPU readback failed");
            yield break;
        }

        byte[] pixels = request.GetData<byte>().ToArray();
        Task<byte[]> encode = Task.Run(() => Encode(pixels));
        while (!encode.IsCompleted)
            yield return null;
        if (encode.IsFaulted)
        {
            Fail(shot, encode.Exception?.GetBaseException().Message ?? "encoding failed");
            yield break;
        }
        shot.Jpeg = encode.Result;
        shot.Done = true;
    }

    private bool Begin(Shot shot)
    {
        try
        {
            Camera? main = Camera.main;
            if (main == null)
            {
                Fail(shot, "there is no player camera");
                return false;
            }
            if (_texture == null)
                _texture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { name = "TwistyJarvisView" };
            if (_camera == null)
            {
                var go = new GameObject("TwistyJarvisViewCamera");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _camera = go.AddComponent<Camera>();
            }

            _camera.enabled = false;
            _camera.CopyFrom(main);
            _camera.stereoTargetEye = StereoTargetEyeMask.None;
            _camera.targetTexture = _texture;
            _camera.rect = new Rect(0f, 0f, 1f, 1f);
            _camera.ResetProjectionMatrix();
            _camera.ResetWorldToCameraMatrix();
            _camera.ResetCullingMatrix();
            _camera.fieldOfView = VerticalFov;
            _camera.aspect = (float)Width / Height;
            _camera.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);

            _hideOwnUi(true);
            _camera.enabled = true;
            return true;
        }
        catch (Exception ex)
        {
            Log.Once("Jarvis.ViewCapture", ex);
            End();
            Fail(shot, ex.Message);
            return false;
        }
    }

    private void End()
    {
        if (_camera != null)
            _camera.enabled = false;
        _hideOwnUi(false);
    }

    private static void Fail(Shot shot, string error)
    {
        shot.Error = error;
        shot.Done = true;
    }

    private static byte[] Encode(byte[] pixels)
    {
        byte[] jpeg = ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_UNorm, Width, Height, 0, Quality);
        if (jpeg.Length > LargeBytes)
            jpeg = ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_UNorm, Width, Height, 0, LowQuality);
        return jpeg;
    }
}
