using System;
using System.Collections.Generic;
using UnityEngine;

// Session-local FIFO; duplicate callbacks cannot prolong or repeat a visible message.
public sealed class FeedbackMessageQueue
{
    readonly Queue<string> pending = new Queue<string>();
    readonly HashSet<string> messages = new HashSet<string>(StringComparer.Ordinal);
    float until;
    public string Current { get; private set; }
    public int Count => messages.Count;

    public void Enqueue(string message, float now)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Update(now);
        message = message.Trim();
        if (!messages.Add(message)) return;
        pending.Enqueue(message);
        if (Current == null) Next(now);
    }
    public void Update(float now)
    {
        if (Current == null || now < until) return;
        messages.Remove(Current);
        Current = null;
        Next(now);
    }
    void Next(float now)
    {
        if (pending.Count == 0) return;
        Current = pending.Dequeue();
        until = now + Math.Min(8f, Math.Max(3.5f, Current.Length * .045f)) - 1.5f;
    }
    public void Clear() { pending.Clear(); messages.Clear(); Current = null; }
}

public partial class NewGameUIManager
{
    readonly FeedbackMessageQueue feedbackMessages = new FeedbackMessageQueue();
    readonly Vector3[] feedbackCorners = new Vector3[4];
    GUIStyle feedbackStyle;

    public void ShowFeedback(string message) => feedbackMessages.Enqueue(message, Time.unscaledTime);

    Rect FeedbackBounds(float scale, float height)
    {
        float center = Screen.width * .5f;
        float top = Screen.height - 220f * scale;
        var anchor = sliderPanel != null ? sliderPanel.transform as RectTransform : null;
        if (anchor != null)
        {
            Canvas canvas = anchor.GetComponentInParent<Canvas>(true);
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            anchor.GetWorldCorners(feedbackCorners);
            Vector2 left = RectTransformUtility.WorldToScreenPoint(camera, feedbackCorners[1]);
            Vector2 right = RectTransformUtility.WorldToScreenPoint(camera, feedbackCorners[2]);
            center = (left.x + right.x) * .5f;
            top = Screen.height - Mathf.Max(left.y, right.y);
        }
        float width = Mathf.Min(760f * scale, Mathf.Max(1f, Screen.width - 24f));
        return new Rect(Mathf.Clamp(center - width * .5f, 12f, Mathf.Max(12f, Screen.width - width - 12f)),
            Mathf.Clamp(top - height - 12f * scale, 12f, Mathf.Max(12f, Screen.height - height - 12f)), width, height);
    }

    void DrawFeedback()
    {
        // Repaint-only labels neither consume mouse events nor add a raycast target.
        if (Event.current.type != EventType.Repaint || feedbackMessages.Current == null) return;
        float scale = Mathf.Clamp(Screen.height / 1080f, .8f, 1.6f);
        if (feedbackStyle == null)
            feedbackStyle = DialogTextStyle(diplomaticBodyFont != null ? diplomaticBodyFont
                : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), 22, DialogPaper);
        feedbackStyle.alignment = TextAnchor.MiddleCenter;
        feedbackStyle.fontSize = Mathf.RoundToInt(22f * scale);
        var content = new GUIContent(feedbackMessages.Current);
        Rect bounds = FeedbackBounds(scale, 1f);
        float width = Mathf.Min(bounds.width, feedbackStyle.CalcSize(content).x + 32f * scale);
        float height = feedbackStyle.CalcHeight(content, width - 32f * scale) + 24f * scale;
        bounds = FeedbackBounds(scale, height);
        bounds.x += (bounds.width - width) * .5f;
        bounds.width = width;
        int previousDepth = GUI.depth;
        Color previousColor = GUI.color, previousContent = GUI.contentColor;
        try
        {
            GUI.depth = -900;
            GUI.color = GUI.contentColor = Color.white;
            // Draw the translucent fill once; a full background under the border makes it opaque.
            DialogFill(bounds, new Color(.06f, .1f, .16f, .9f));
            Color edge = new Color(.5f, .44f, .3f, .9f);
            DialogFill(new Rect(bounds.x, bounds.y, bounds.width, 1f), edge);
            DialogFill(new Rect(bounds.x, bounds.yMax - 1f, bounds.width, 1f), edge);
            DialogFill(new Rect(bounds.x, bounds.y, 1f, bounds.height), edge);
            DialogFill(new Rect(bounds.xMax - 1f, bounds.y, 1f, bounds.height), edge);
            GUI.Label(new Rect(bounds.x + 16f * scale, bounds.y + 12f * scale,
                bounds.width - 32f * scale, bounds.height - 24f * scale), content, feedbackStyle);
        }
        finally { GUI.depth = previousDepth; GUI.color = previousColor; GUI.contentColor = previousContent; }
    }
}
