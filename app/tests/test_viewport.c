#include "common.h"

#include <assert.h>
#include <math.h>

#include "viewport.h"

static bool
near(float a, float b) {
    return fabsf(a - b) < 0.01f;
}

static const struct sc_size window = {1920, 1080};

// a 1080x2400 phone with render-fit "letterbox" and "cover"
static const SDL_FRect letterbox = {717, 0, 486, 1080};
static const SDL_FRect cover = {0, -1593.333f, 1920, 4266.667f};

static void test_default(void) {
    struct sc_viewport vp;
    sc_viewport_init(&vp);

    SDL_FRect r = letterbox;
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.x, 717) && near(r.y, 0) && near(r.w, 486)
            && near(r.h, 1080));

    r = cover;
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.x, 0) && near(r.y, -1593.333f));
    assert(sc_viewport_is_default(&vp));
}

static void test_pan_limits(void) {
    struct sc_viewport vp;
    sc_viewport_init(&vp);

    // The top of the content can be reached, but not more
    vp.pan_x = 5;
    vp.pan_y = 5;
    SDL_FRect r = cover;
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.x, 0) && near(r.y, 0));
    assert(near(vp.pan_y * r.h, 1593.333f));

    vp.pan_y = -5;
    r = cover;
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.y + r.h, 1080));

    // Nothing to move if the content fits
    vp.pan_x = 1;
    vp.pan_y = 1;
    r = letterbox;
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.x, 717) && near(r.y, 0));
    assert(sc_viewport_is_default(&vp));
}

static void test_zoom_at(void) {
    struct sc_viewport vp;
    sc_viewport_init(&vp);
    SDL_FRect r = cover;
    sc_viewport_apply(&vp, window, &r);

    // The content under the mouse must not move
    float x = 400;
    float y = 900;
    float fx = (x - r.x) / r.w;
    float fy = (y - r.y) / r.h;
    for (int i = 0; i < 10; ++i) {
        sc_viewport_zoom_at(&vp, vp.zoom + 0.2f, &cover, &r, x, y);
        r = cover;
        sc_viewport_apply(&vp, window, &r);
        assert(near((x - r.x) / r.w, fx) && near((y - r.y) / r.h, fy));
    }
    assert(near(vp.zoom, 3));

    sc_viewport_zoom_at(&vp, 100, &cover, &r, x, y);
    assert(vp.zoom == SC_VIEWPORT_ZOOM_MAX);

    // Zooming out in a letterboxed window restores the initial rectangle
    sc_viewport_init(&vp);
    r = letterbox;
    sc_viewport_zoom_at(&vp, 4, &letterbox, &r, 720, 10);
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.w, 1944));
    sc_viewport_zoom_at(&vp, 0, &letterbox, &r, 1200, 1000);
    r = letterbox;
    sc_viewport_apply(&vp, window, &r);
    assert(near(r.x, 717) && near(r.y, 0) && near(r.w, 486));
    assert(sc_viewport_is_default(&vp));
}

int main(int argc, char *argv[]) {
    (void) argc;
    (void) argv;

    test_default();
    test_pan_limits();
    test_zoom_at();
    return 0;
}
