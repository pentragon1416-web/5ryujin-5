using UnityEngine;
using UnityEngine.UI;

public static class ScrollableListUtility
{
    public static Transform Configure(Transform panel)
    {
        if (panel == null)
        {
            return null;
        }

        // ScrollRect requires a RectTransform. When it is added to an object
        // with a normal Transform, Unity replaces that Transform, so the old
        // reference becomes a destroyed object. Add ScrollRect first and use
        // its current Transform for all subsequent setup.
        ScrollRect scrollRect = panel.GetComponent<ScrollRect>();
        if (scrollRect == null)
        {
            scrollRect = panel.gameObject.AddComponent<ScrollRect>();
            panel = scrollRect.transform;
        }

        Transform existingContent = panel.Find("ScrollContent");
        if (existingContent != null)
        {
            return existingContent;
        }

        DisableLayoutComponent<VerticalLayoutGroup>(panel);
        DisableLayoutComponent<ContentSizeFitter>(panel);

        GameObject viewportObject = new GameObject(
            "Viewport",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(RectMask2D));
        viewportObject.layer = panel.gameObject.layer;
        RectTransform viewport = viewportObject.GetComponent<RectTransform>();
        viewport.SetParent(panel, false);
        StretchToParent(viewport);
        viewport.offsetMax = new Vector2(-24f, 0f);
        Image viewportImage = viewportObject.GetComponent<Image>();
        viewportImage.color = new Color(1f, 1f, 1f, 0f);

        GameObject contentObject = new GameObject(
            "ScrollContent",
            typeof(RectTransform),
            typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        contentObject.layer = panel.gameObject.layer;
        RectTransform content = contentObject.GetComponent<RectTransform>();
        content.SetParent(viewport, false);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = Vector2.zero;

        VerticalLayoutGroup layout = contentObject.GetComponent<VerticalLayoutGroup>();
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        ContentSizeFitter fitter = contentObject.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scrollRect.viewport = viewport;
        scrollRect.content = content;
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.scrollSensitivity = 40f;

        Scrollbar verticalScrollbar =
            CreateVerticalScrollbar(panel);

        scrollRect.verticalScrollbar = verticalScrollbar;
        scrollRect.verticalScrollbarVisibility =
            ScrollRect.ScrollbarVisibility.Permanent;
        scrollRect.verticalScrollbarSpacing = 4f;

        return content;
    }

    private static Scrollbar CreateVerticalScrollbar(
        Transform panel)
    {
        GameObject scrollbarObject = new GameObject(
            "Scrollbar Vertical",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Scrollbar));
        scrollbarObject.layer = panel.gameObject.layer;

        RectTransform scrollbarRect =
            scrollbarObject.GetComponent<RectTransform>();
        scrollbarRect.SetParent(panel, false);
        scrollbarRect.anchorMin = new Vector2(1f, 0f);
        scrollbarRect.anchorMax = new Vector2(1f, 1f);
        scrollbarRect.pivot = new Vector2(1f, 1f);
        scrollbarRect.anchoredPosition = Vector2.zero;
        scrollbarRect.sizeDelta = new Vector2(20f, 0f);

        Image background = scrollbarObject.GetComponent<Image>();
        background.color = new Color32(0, 80, 40, 255);

        GameObject slidingAreaObject = new GameObject(
            "Sliding Area",
            typeof(RectTransform));
        slidingAreaObject.layer = panel.gameObject.layer;
        RectTransform slidingArea =
            slidingAreaObject.GetComponent<RectTransform>();
        slidingArea.SetParent(scrollbarRect, false);
        StretchToParent(slidingArea);
        slidingArea.offsetMin = new Vector2(3f, 3f);
        slidingArea.offsetMax = new Vector2(-3f, -3f);

        GameObject handleObject = new GameObject(
            "Handle",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image));
        handleObject.layer = panel.gameObject.layer;
        RectTransform handleRect =
            handleObject.GetComponent<RectTransform>();
        handleRect.SetParent(slidingArea, false);
        StretchToParent(handleRect);

        Image handleImage = handleObject.GetComponent<Image>();
        handleImage.color = Color.white;

        Scrollbar scrollbar =
            scrollbarObject.GetComponent<Scrollbar>();
        scrollbar.handleRect = handleRect;
        scrollbar.targetGraphic = handleImage;
        scrollbar.direction =
            Scrollbar.Direction.BottomToTop;

        return scrollbar;
    }

    private static void DisableLayoutComponent<T>(Transform target)
        where T : Behaviour
    {
        T component = target.GetComponent<T>();
        if (component != null)
        {
            component.enabled = false;
        }
    }

    private static void StretchToParent(RectTransform rectTransform)
    {
        rectTransform.anchorMin = Vector2.zero;
        rectTransform.anchorMax = Vector2.one;
        rectTransform.pivot = new Vector2(0.5f, 0.5f);
        rectTransform.anchoredPosition = Vector2.zero;
        rectTransform.sizeDelta = Vector2.zero;
    }
}
