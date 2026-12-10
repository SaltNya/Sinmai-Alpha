using System;
using System.Collections.Generic;
using UnityEngine;

namespace SinmaiAlpha.Notes;

public partial class CustomNoteTypes
{
    private static readonly VisualFrame[] PlayerVisualFrames = { new(), new() };
    // UpdateNotes and renderer overrides run on Unity's main thread.
    private static VisualFrame paintingFrame;

    private sealed class VisualFrame
    {
        private List<VisualOverlay> previous = new(), current = new();
        internal uint Generation;

        internal void Begin()
        {
            Generation++;
            foreach (var part in previous)
                if (part.Frame == this) part.Restore();
        }

        internal void Track(VisualOverlay part)
        {
            if (part.Frame == this && part.Generation == Generation) return;
            current.Add(part);
            part.Frame = this;
            part.Generation = Generation;
        }

        internal void End()
        {
            // A note, guide or reserve sprite can be retired or reassigned during
            // the native update. Drop any override not renewed by a live lease.
            foreach (var part in previous)
                if (part.Frame == this && part.Generation != Generation)
                {
                    part.Restore();
                    part.Frame = null;
                }
            previous.Clear();
            var spare = previous;
            previous = current;
            current = spare;
        }

        internal void Clear()
        {
            foreach (var part in previous)
                if (part.Frame == this) { part.Restore(); part.Frame = null; }
            foreach (var part in current)
                if (part.Frame == this) { part.Restore(); part.Frame = null; }
            previous.Clear();
            current.Clear();
        }
    }

    private sealed class VisualOverlay
    {
        internal SpriteRenderer Native, Render;
        internal Sprite TransparentSprite;
        internal Material TransparentMaterial;
        internal bool Applied { get; private set; }

        internal void ShowOverlay()
        {
            Applied = true;
            paintingFrame?.Track(this);
            Native.enabled = false;
            Render.gameObject.SetActive(true);
        }

        internal void Restore()
        {
            if (!Applied) return;
            if (Native != null) Native.enabled = true;
            if (Render != null) Render.gameObject.SetActive(false);
            Applied = false;
        }

        internal VisualFrame Frame;
        internal uint Generation;
        private SpriteRenderer layoutRenderer;
        private SpriteDrawMode drawMode;
        private SpriteTileMode tileMode;
        private SpriteMaskInteraction mask;
        private Vector2 size;
        private float threshold, scaleX, scaleY, rotationAngle;
        private Vector3 position;
        private Quaternion rotation;
        private int layer, order;
        private bool flipX, flipY;

        // The child is private to this overlay. The sources are still sampled on
        // every visible frame so native changes to layering, flips or hold size win.
        internal void SyncGeometry(SpriteRenderer native, SpriteRenderer holdBody, float x, float y, float angle)
        {
            bool first = !ReferenceEquals(layoutRenderer, Render);
            layoutRenderer = Render;
            var mode = native.drawMode;
            bool changedMode = first || mode != drawMode;
            if (changedMode) Render.drawMode = drawMode = mode;
            if (mode != SpriteDrawMode.Simple)
            {
                var nextSize = native.size;
                if (changedMode || !size.Equals(nextSize)) Render.size = size = nextSize;
                if (mode == SpriteDrawMode.Tiled)
                {
                    var tile = native.tileMode;
                    if (changedMode || tileMode != tile) Render.tileMode = tileMode = tile;
                    float t = native.adaptiveModeThreshold;
                    if (changedMode || t != threshold) Render.adaptiveModeThreshold = threshold = t;
                }
            }
            bool fx = native.flipX, fy = native.flipY;
            if (first || fx != flipX) Render.flipX = flipX = fx;
            if (first || fy != flipY) Render.flipY = flipY = fy;
            int sortingLayer = native.sortingLayerID, sortingOrder = native.sortingOrder;
            if (first || sortingLayer != layer) Render.sortingLayerID = layer = sortingLayer;
            if (first || sortingOrder != order) Render.sortingOrder = order = sortingOrder;
            var interaction = native.maskInteraction;
            if (first || mask != interaction) Render.maskInteraction = mask = interaction;
            var transform = Render.transform;
            if (first || angle != rotationAngle)
            {
                rotationAngle = angle;
                rotation = Quaternion.Euler(0, 0, angle);
                transform.localRotation = rotation;
            }
            var offset = Vector3.zero;
            if (angle != 0 && holdBody != null)
            {
                var head = Vector3.up * (Math.Max(0, holdBody.size.y - 140) * .5f);
                var pivot = native.transform.InverseTransformPoint(holdBody.transform.TransformPoint(head));
                offset = pivot - rotation * pivot;
            }
            if (first || !position.Equals(offset)) transform.localPosition = position = offset;
            if (first || x != scaleX || y != scaleY)
            {
                scaleX = x; scaleY = y;
                transform.localScale = new Vector3(x, y, 1);
            }
        }
    }
}
