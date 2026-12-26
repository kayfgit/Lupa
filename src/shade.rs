//! The picture of the spotlight: black with a clear, soft-edged circle.

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Rect {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

/// How far the picture goes from the circle's center to each side.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Reach {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

fn needed(distance: i32, level: f64) -> i32 {
    (f64::from(distance) / level).ceil() as i32 + 1
}

impl Reach {
    /// How far it must go to cover the magnified view with the cursor at this point. While zooming,
    /// this keeps it near the size of the screens; big ones take long enough to make the mouse lag.
    pub fn from_cursor((x, y): (i32, i32), screen: Rect, level: f64) -> Self {
        Self {
            left: needed(x - screen.left, level),
            top: needed(y - screen.top, level),
            right: needed(screen.right - x, level),
            bottom: needed(screen.bottom - y, level),
        }
    }

    /// Enough for any cursor position, so that once zoomed the picture never has to be redrawn.
    pub fn from_anywhere(screen: Rect, level: f64) -> Self {
        let x = needed(screen.right - screen.left, level);
        let y = needed(screen.bottom - screen.top, level);
        Self { left: x, top: y, right: x, bottom: y }
    }

    pub fn covers(&self, other: &Self) -> bool {
        self.left >= other.left && self.top >= other.top && self.right >= other.right && self.bottom >= other.bottom
    }
}

/// The circle, in pixels. `dim` is how dark it is outside: 0 is no dimming, 255 solid black.
#[derive(Clone, Copy, Debug)]
pub struct Circle {
    pub center: (i32, i32),
    pub radius: f64,
    pub edge: f64,
    pub dim: u8,
}

/// Draws one area of a picture that's `width` pixels wide. Pixels are premultiplied BGRA; since the
/// dimming is black, only the alpha byte is set.
pub fn fill(pixels: &mut [u32], width: usize, circle: Circle, area: Rect) {
    let (cx, cy) = (f64::from(circle.center.0), f64::from(circle.center.1));
    let outer = circle.radius + circle.edge;
    let dimmed = u32::from(circle.dim) << 24;
    let from = area.left.max((cx - outer) as i32);
    let to = area.right.min((cx + outer).ceil() as i32);

    for y in area.top..area.bottom {
        let start = y as usize * width;
        pixels[start + area.left as usize..start + area.right as usize].fill(dimmed);
        let dy = f64::from(y) + 0.5 - cy;
        if dy.abs() >= outer || from >= to {
            continue;
        }
        for (x, pixel) in (from..to).zip(&mut pixels[start + from as usize..start + to as usize]) {
            let dx = f64::from(x) + 0.5 - cx;
            let distance = (dx * dx + dy * dy).sqrt();
            let t = if distance <= circle.radius {
                0.0
            } else if distance >= outer {
                1.0
            } else {
                (distance - circle.radius) / circle.edge
            };
            let t = t * t * (3.0 - 2.0 * t); // smoothstep for a softer edge
            *pixel = ((f64::from(circle.dim) * t).round_ties_even() as u32) << 24;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const WIDTH: i32 = 100;
    const HEIGHT: i32 = 60;
    const WHOLE: Rect = Rect { left: 0, top: 0, right: WIDTH, bottom: HEIGHT };

    fn paint(steps: &[(Rect, f64, f64)]) -> Vec<u32> {
        let mut pixels = vec![0; (WIDTH * HEIGHT) as usize];
        for &(area, radius, edge) in steps {
            fill(&mut pixels, WIDTH as usize, Circle { center: (WIDTH / 2, HEIGHT / 2), radius, edge, dim: 200 }, area);
        }
        pixels
    }

    fn alpha(pixel: u32) -> u32 {
        pixel >> 24
    }

    #[test]
    fn clear_in_the_middle_and_dim_outside() {
        let pixels = paint(&[(WHOLE, 10.0, 5.0)]);
        assert_eq!(alpha(pixels[30 * 100 + 50]), 0);
        assert_eq!(alpha(pixels[0]), 200);
        assert!((1..200).contains(&alpha(pixels[30 * 100 + 62])));
    }

    #[test]
    fn zero_width_edge_is_sharp() {
        assert!(paint(&[(WHOLE, 10.0, 0.0)]).iter().all(|&p| alpha(p) == 0 || alpha(p) == 200));
    }

    // The picture has to reach every corner of every monitor, and still cover them all from any cursor
    // position once the zoom has settled.
    #[test]
    fn reaches_all_monitors() {
        for (left, top, width, height) in [(0, 0, 1920, 1080), (-1920, -200, 2944, 1080), (-3840, -2160, 7680, 4320)] {
            let screen = Rect { left, top, right: left + width, bottom: top + height };
            for level in [1.0, 1.37, 2.0, 20.0] {
                for (x, y) in [(left, top), (screen.right - 1, screen.bottom - 1), (0, 0)] {
                    for reach in [Reach::from_cursor((x, y), screen, level), Reach::from_anywhere(screen, level)] {
                        // What's visible: the screens, shrunk towards the cursor.
                        assert!(f64::from(-reach.left) <= f64::from(screen.left - x) / level);
                        assert!(f64::from(-reach.top) <= f64::from(screen.top - y) / level);
                        assert!(f64::from(reach.right) >= f64::from(screen.right - x) / level);
                        assert!(f64::from(reach.bottom) >= f64::from(screen.bottom - y) / level);
                    }
                }
            }
        }
    }

    // Animation frames only redraw the area around the circle; the result has to be the same as a full redraw.
    #[test]
    fn redrawing_just_the_circle_matches_a_full_redraw() {
        let around = Rect { left: 29, top: 9, right: 71, bottom: 51 };
        assert_eq!(paint(&[(WHOLE, 8.0, 4.0)]), paint(&[(WHOLE, 16.0, 4.0), (around, 8.0, 4.0)]));
    }
}
