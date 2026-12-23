#ifndef SC_VIEWPORT_H
#define SC_VIEWPORT_H

#include "common.h"

#include <stdbool.h>
#include <SDL3/SDL_rect.h>

#include "coords.h"

// Zoom and position of the content within the window (YFMirror)

#define SC_VIEWPORT_ZOOM_MIN 1.0f
#define SC_VIEWPORT_ZOOM_MAX 4.0f

struct sc_viewport {
    float zoom; // >= 1
    // Offset from the default position, as a fraction of the zoomed content
    // size (so that it still makes sense once the window is resized)
    float pan_x;
    float pan_y;
};

static inline void
sc_viewport_init(struct sc_viewport *vp) {
    vp->zoom = SC_VIEWPORT_ZOOM_MIN;
    vp->pan_x = 0;
    vp->pan_y = 0;
}

static inline bool
sc_viewport_is_default(const struct sc_viewport *vp) {
    return vp->zoom == SC_VIEWPORT_ZOOM_MIN && !vp->pan_x && !vp->pan_y;
}

// Apply the zoom and the offset on one axis.
//
// If the content is larger than the window, it always covers the window: the
// offset is limited accordingly (and *pan is updated).
static inline void
sc_viewport_apply_axis(float window, float zoom, float *pan, float *pos,
                       float *size) {
    float zoomed = *size * zoom;
    float origin = *pos + (*size - zoomed) / 2.f;
    if (zoomed > window) {
        float p = origin + *pan * zoomed;
        if (p > 0) {
            p = 0;
        } else if (p < window - zoomed) {
            p = window - zoomed;
        }
        *pan = (p - origin) / zoomed;
        *pos = p;
    } else {
        *pan = 0;
        *pos = origin;
    }
    *size = zoomed;
}

// Convert the content rectangle without viewport to the visible one
static inline void
sc_viewport_apply(struct sc_viewport *vp, struct sc_size window,
                  SDL_FRect *rect) {
    sc_viewport_apply_axis(window.width, vp->zoom, &vp->pan_x, &rect->x,
                           &rect->w);
    sc_viewport_apply_axis(window.height, vp->zoom, &vp->pan_y, &rect->y,
                           &rect->h);
}

static inline float
sc_viewport_anchor_axis(float base_pos, float base_size, float pos, float size,
                        float zoom, float anchor) {
    float zoomed = base_size * zoom;
    float origin = base_pos + (base_size - zoomed) / 2.f;
    float target = anchor - (anchor - pos) / size * zoomed;
    return (target - origin) / zoomed;
}

// Change the zoom so that the content at the anchor point does not move
//
// base: the content rectangle without viewport
// rect: the current content rectangle (with the current viewport applied)
static inline void
sc_viewport_zoom_at(struct sc_viewport *vp, float zoom, const SDL_FRect *base,
                    const SDL_FRect *rect, float x, float y) {
    if (zoom < SC_VIEWPORT_ZOOM_MIN) {
        zoom = SC_VIEWPORT_ZOOM_MIN;
    } else if (zoom > SC_VIEWPORT_ZOOM_MAX) {
        zoom = SC_VIEWPORT_ZOOM_MAX;
    }
    vp->zoom = zoom;
    vp->pan_x = sc_viewport_anchor_axis(base->x, base->w, rect->x, rect->w,
                                        zoom, x);
    vp->pan_y = sc_viewport_anchor_axis(base->y, base->h, rect->y, rect->h,
                                        zoom, y);
}

#endif
