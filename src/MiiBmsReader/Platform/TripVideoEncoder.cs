using Android.Graphics;
using Android.Media;
using Android.Opengl;
using Android.Views;
using Java.Nio;

namespace MiiBmsReader.Platform;

/// <summary>
/// Schreibt Bitmaps als H.264-Video in eine MP4-Datei (MediaCodec + MediaMuxer, ohne Zusatzbibliothek).
/// Die Bilder gehen über OpenGL ES in die Eingabefläche des Encoders: nur so lässt sich der Zeitstempel
/// jedes Bildes selbst setzen, und die Farbumrechnung macht der Encoder.
/// Alle Aufrufe müssen aus demselben Thread kommen (OpenGL-Kontext).
/// </summary>
public sealed class TripVideoEncoder : IDisposable
{
    private const string Mime = "video/avc";
    private const int EglRecordableAndroid = 0x3142;

    private readonly int _fps;
    private readonly MediaCodec _codec;
    private readonly MediaCodec.BufferInfo _info = new();
    private readonly MediaMuxer _muxer;
    private Surface? _surface;
    private EGLDisplay? _display;
    private EGLContext? _context;
    private EGLSurface? _eglSurface;
    private int _program, _texture, _track = -1;
    private bool _started, _muxing, _textureReady;

    public int Width { get; }
    public int Height { get; }

    /// <summary>Nimmt die erste Größe aus <paramref name="sizes"/>, die ein Encoder des Geräts annimmt.</summary>
    public TripVideoEncoder(string path, IEnumerable<(int W, int H)> sizes, int fps)
    {
        _fps = fps;
        MediaCodec? codec = null;
        Exception? last = null;
        foreach (var (w, h) in sizes)
        {
            codec = TryConfigure(w, h, fps, ref last);
            if (codec is null) continue;
            (Width, Height) = (w, h);
            break;
        }
        _codec = codec ?? throw new NotSupportedException("H.264-Encoder", last);
        try
        {
            _muxer = new MediaMuxer(path, MuxerOutputType.Mpeg4);
            _surface = _codec.CreateInputSurface();
            _codec.Start();
            _started = true;
            InitGl();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static MediaCodec? TryConfigure(int w, int h, int fps, ref Exception? last)
    {
        MediaCodec? codec = null;
        try
        {
            using var format = MediaFormat.CreateVideoFormat(Mime, w, h);
            format.SetInteger(MediaFormat.KeyColorFormat, (int)MediaCodecCapabilities.Formatsurface);
            format.SetInteger(MediaFormat.KeyBitRate, Math.Clamp((int)(w * (long)h * fps / 8), 2_000_000, 10_000_000));
            format.SetInteger(MediaFormat.KeyFrameRate, fps);
            format.SetInteger(MediaFormat.KeyIFrameInterval, 2);
            using var list = new MediaCodecList(MediaCodecListKind.RegularCodecs);
            if (list.FindEncoderForFormat(format) is not { } name) return null;
            codec = MediaCodec.CreateByCodecName(name);
            codec.Configure(format, null, null, MediaCodecConfigFlags.Encode);
            return codec;
        }
        catch (Java.Lang.Exception ex) // CodecException, IllegalArgument … → nächste Größe
        {
            last = ex;
            codec?.Release();
            return null;
        }
    }

    // ---------------------------------------------------------------- Bilder schreiben

    public void AddFrame(Bitmap bitmap, int index)
    {
        Drain(end: false); // vor dem Zeichnen leeren, sonst kann die Eingabefläche blockieren
        GLES20.GlViewport(0, 0, Width, Height);
        GLES20.GlBindTexture(GLES20.GlTexture2d, _texture);
        if (_textureReady) GLUtils.TexSubImage2D(GLES20.GlTexture2d, 0, 0, 0, bitmap);
        else GLUtils.TexImage2D(GLES20.GlTexture2d, 0, bitmap, 0);
        _textureReady = true;
        GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
        Check(GLES20.GlGetError() == GLES20.GlNoError, "glDrawArrays");
        EGLExt.EglPresentationTimeANDROID(_display, _eglSurface, index * 1_000_000_000L / _fps);
        Check(EGL14.EglSwapBuffers(_display, _eglSurface), "eglSwapBuffers");
    }

    /// <summary>Restliche Daten schreiben und die Datei abschließen.</summary>
    public void Finish()
    {
        _codec.SignalEndOfInputStream();
        Drain(end: true);
        Check(_muxing, "MediaMuxer");
        _muxing = false;
        _muxer.Stop();
    }

    private void Drain(bool end)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            int i = _codec.DequeueOutputBuffer(_info, end ? 10_000 : 0);
            if (i == (int)MediaCodecInfoState.TryAgainLater)
            {
                if (!end) return;
                if (DateTime.UtcNow > deadline) throw new System.TimeoutException("MediaCodec");
            }
            else if (i == (int)MediaCodecInfoState.OutputFormatChanged)
            {
                _track = _muxer.AddTrack(_codec.OutputFormat);
                _muxer.Start();
                _muxing = true;
            }
            else if (i >= 0)
            {
                bool config = (_info.Flags & MediaCodecBufferFlags.CodecConfig) != 0; // steckt schon im Format
                if (_info.Size > 0 && !config && _muxing)
                    _muxer.WriteSampleData(_track, _codec.GetOutputBuffer(i)!, _info);
                bool eos = (_info.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
                _codec.ReleaseOutputBuffer(i, false);
                if (eos) return;
            }
        }
    }

    // ---------------------------------------------------------------- OpenGL: Bitmap bildfüllend zeichnen

    private void InitGl()
    {
        _display = EGL14.EglGetDisplay(EGL14.EglDefaultDisplay);
        var version = new int[2];
        Check(EGL14.EglInitialize(_display, version, 0, version, 1), "eglInitialize");
        int[] attribs =
        [
            EGL14.EglRedSize, 8, EGL14.EglGreenSize, 8, EGL14.EglBlueSize, 8, EGL14.EglAlphaSize, 8,
            EGL14.EglRenderableType, EGL14.EglOpenglEs2Bit, EglRecordableAndroid, 1, EGL14.EglNone,
        ];
        var configs = new EGLConfig[1];
        var count = new int[1];
        Check(EGL14.EglChooseConfig(_display, attribs, 0, configs, 0, 1, count, 0) && count[0] > 0, "eglChooseConfig");
        _context = EGL14.EglCreateContext(_display, configs[0], EGL14.EglNoContext,
                                          [EGL14.EglContextClientVersion, 2, EGL14.EglNone], 0);
        Check(EGL14.EglGetError() == EGL14.EglSuccess, "eglCreateContext");
        _eglSurface = EGL14.EglCreateWindowSurface(_display, configs[0], _surface, [EGL14.EglNone], 0);
        Check(EGL14.EglGetError() == EGL14.EglSuccess, "eglCreateWindowSurface");
        Check(EGL14.EglMakeCurrent(_display, _eglSurface, _eglSurface, _context), "eglMakeCurrent");

        _program = GLES20.GlCreateProgram();
        foreach (var (type, source) in new[]
        {
            (GLES20.GlVertexShader, """
                attribute vec2 p;
                varying vec2 uv;
                void main() { uv = vec2(p.x, 1.0 - p.y); gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0); }
                """),
            (GLES20.GlFragmentShader, """
                precision mediump float;
                varying highp vec2 uv;
                uniform sampler2D tex;
                void main() { gl_FragColor = vec4(texture2D(tex, uv).rgb, 1.0); }
                """),
        })
        {
            int shader = GLES20.GlCreateShader(type);
            GLES20.GlShaderSource(shader, source);
            GLES20.GlCompileShader(shader);
            GLES20.GlAttachShader(_program, shader);
        }
        GLES20.GlLinkProgram(_program);
        var ok = new int[1];
        GLES20.GlGetProgramiv(_program, GLES20.GlLinkStatus, ok, 0);
        Check(ok[0] == GLES20.GlTrue, "glLinkProgram " + GLES20.GlGetProgramInfoLog(_program));
        GLES20.GlUseProgram(_program);

        var quad = ByteBuffer.AllocateDirect(8 * 4).Order(ByteOrder.NativeOrder()!).AsFloatBuffer();
        quad.Put([0f, 0f, 1f, 0f, 0f, 1f, 1f, 1f]);
        quad.Position(0);
        int p = GLES20.GlGetAttribLocation(_program, "p");
        // in einen GL-Puffer kopieren, damit GL keinen Zeiger auf Java-Speicher behält
        var ids = new int[1];
        GLES20.GlGenBuffers(1, ids, 0);
        GLES20.GlBindBuffer(GLES20.GlArrayBuffer, ids[0]);
        GLES20.GlBufferData(GLES20.GlArrayBuffer, 8 * 4, quad, GLES20.GlStaticDraw);
        GLES20.GlEnableVertexAttribArray(p);
        GLES20.GlVertexAttribPointer(p, 2, GLES20.GlFloat, false, 0, 0);

        GLES20.GlGenTextures(1, ids, 0);
        _texture = ids[0];
        GLES20.GlBindTexture(GLES20.GlTexture2d, _texture);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
        Check(GLES20.GlGetError() == GLES20.GlNoError, "OpenGL");
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("Video-Encoder: " + step);
    }

    public void Dispose()
    {
        // Aufräumen auch nach Abbruch oder Fehler: jeder Schritt für sich, damit keiner die anderen verhindert
        static void Quiet(Action a) { try { a(); } catch (Java.Lang.Exception) { } }
        if (_display is not null)
        {
            Quiet(() => EGL14.EglMakeCurrent(_display, EGL14.EglNoSurface, EGL14.EglNoSurface, EGL14.EglNoContext));
            if (_eglSurface is not null) Quiet(() => EGL14.EglDestroySurface(_display, _eglSurface));
            if (_context is not null) Quiet(() => EGL14.EglDestroyContext(_display, _context));
            Quiet(() => EGL14.EglReleaseThread());
            _display = null;
        }
        if (_started) Quiet(_codec.Stop);
        _started = false;
        Quiet(_codec.Release);
        if (_surface is not null) Quiet(_surface.Release);
        _surface = null;
        if (_muxing) Quiet(_muxer.Stop);
        _muxing = false;
        if (_muxer is not null) Quiet(_muxer.Release);
    }
}
