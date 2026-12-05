
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin;

public static class DebugDisplay
{
    private static float textScale = 1.0f;
    private static float lineSpacing = 25f;

    private static Vector2 position = new Vector2(20, 100);

    public static void DrawText(string text, Color color)
    {
        MyRenderProxy.DebugDrawText2D(
            position,
            text,
            color,
            textScale
        );

        position.Y += lineSpacing;
    }

    public static void BeginFrame()
    {
        position = new Vector2(20, 100);
    }

    public static void SetPosition(float x, float y)
    {
        position = new Vector2(x, y);
    }

    public static void SetTextScale(float scale)
    {
        textScale = scale;
    }

    public static void SetLineSpacing(float spacing)
    {
        lineSpacing = spacing;
    }
}
