using NUnit.Framework;
using RimAgent.UI;
using UnityEngine;

namespace RimAgent.Tests.UI;

[TestFixture]
public sealed class FloatingAnchorTests
{
    private const float AvatarSize = 76f;
    private const float ScreenW = 1920f;
    private const float ScreenH = 1080f;
    private static readonly Vector2 WindowSize = new(800f, 600f);

    [Test]
    public void OrbOnLeftHalfExpandsRightward()
    {
        var orb = new Vector2(350f, 440f);
        Rect expanded = FloatingAnchor.ExpandedRect(orb, AvatarSize, WindowSize, ScreenW, ScreenH);

        Assert.That(expanded.x, Is.EqualTo(orb.x));
        Assert.That(expanded.y, Is.EqualTo(orb.y));
    }

    [Test]
    public void OrbOnRightHalfExpandsLeftward()
    {
        var orb = new Vector2(1828f, 16f);
        Rect expanded = FloatingAnchor.ExpandedRect(orb, AvatarSize, WindowSize, ScreenW, ScreenH);

        Assert.That(expanded.xMax, Is.EqualTo(orb.x + AvatarSize));
        Assert.That(expanded.y, Is.EqualTo(orb.y));
    }

    [Test]
    public void OrbOnBottomHalfExpandsUpward()
    {
        var orb = new Vector2(1828f, 988f);
        Rect expanded = FloatingAnchor.ExpandedRect(orb, AvatarSize, WindowSize, ScreenW, ScreenH);

        Assert.That(expanded.xMax, Is.EqualTo(orb.x + AvatarSize));
        Assert.That(expanded.yMax, Is.EqualTo(orb.y + AvatarSize));
    }

    [Test]
    public void OrbOnBottomLeftExpandsRightAndUp()
    {
        var orb = new Vector2(100f, 900f);
        Rect expanded = FloatingAnchor.ExpandedRect(orb, AvatarSize, WindowSize, ScreenW, ScreenH);

        Assert.That(expanded.x, Is.EqualTo(orb.x));
        Assert.That(expanded.yMax, Is.EqualTo(orb.y + AvatarSize));
    }

    [Test]
    public void CollapsingWithoutDraggingRestoresExactOrbPositionEvenAfterClamping()
    {
        var orb = new Vector2(600f, 500f);
        var largeWindow = new Vector2(1500f, 700f);
        Rect expanded = FloatingAnchor.ExpandedRect(orb, AvatarSize, largeWindow, ScreenW, ScreenH);

        Vector2 collapsed = FloatingAnchor.CollapsedAvatarPos(expanded, new ExpandedAnchor(orb, expanded.position), AvatarSize, ScreenW, ScreenH);

        Assert.That(collapsed, Is.EqualTo(orb));
    }

    [Test]
    public void CollapsingAfterDraggingWindowAppliesDragDelta()
    {
        var orb = new Vector2(350f, 440f);
        Rect expanded = FloatingAnchor.ExpandedRect(orb, AvatarSize, WindowSize, ScreenW, ScreenH);
        Rect dragged = new(expanded.x + 120f, expanded.y - 40f, expanded.width, expanded.height);

        Vector2 collapsed = FloatingAnchor.CollapsedAvatarPos(dragged, new ExpandedAnchor(orb, expanded.position), AvatarSize, ScreenW, ScreenH);

        Assert.That(collapsed, Is.EqualTo(new Vector2(470f, 400f)));
    }

    [Test]
    public void CollapsingDirectOpenedWindowFallsBackToTopRightClampedToScreen()
    {
        var window = new Rect(200f, 100f, 800f, 600f);

        Vector2 collapsed = FloatingAnchor.CollapsedAvatarPos(window, null, AvatarSize, ScreenW, ScreenH);

        Assert.That(collapsed, Is.EqualTo(new Vector2(200f + 800f - AvatarSize - 8f, 100f)));
    }
}
