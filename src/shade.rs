//! The spotlight: a small picture of a soft-edged circle, and four plain pieces that dim the rest. A
//! picture of everything would be far bigger than all monitors together, and drawing it takes long
//! enough to hold up the mouse.

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Rect {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

/// Where the pieces go to cover the magnified view, with the cursor at this point: a square of twice
/// `half` for the circle, then what's to the left, right, top and bottom of it.
///
/// Their sizes depend only on `half` and the screen, so that zooming and following the cursor just move
/// them. `screen` is all monitors together.
pub fn pieces((x, y): (i32, i32), screen: Rect, level: f64, half: i32) -> [Rect; 5] {
    let (width, height) = (screen.right - screen.left, screen.bottom - screen.top);
    // What's visible is the screen, shrunk towards the cursor. The tall pieces have its middle in theirs,
    // so the more it's zoomed, the more room there is for the view to move before they catch up.
    let middle = f64::from(y) + (f64::from(screen.top + screen.bottom) / 2.0 - f64::from(y)) / level;
    // A pixel more at both ends, for rounding.
    let top = middle.round() as i32 - height / 2 - 1;
    let bottom = top + height + 3;
    let (left, right) = (x - half, x + half);
    [
        Rect { left, top: y - half, right, bottom: y + half },
        Rect { left: left - width, top, right: left, bottom },
        Rect { left: right, top, right: right + width, bottom },
        Rect { left, top: y - half - height, right, bottom: y - half },
        Rect { left, top: y + half, right, bottom: y + half + height },
    ]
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

    // Together the pieces have to dim every corner of every monitor, and never overlap: that would be darker.
    #[test]
    fn pieces_cover_all_monitors_without_overlapping() {
        for (left, top, width, height) in [(0, 0, 1920, 1080), (-1920, -200, 2944, 1081), (-3840, -671, 7680, 2160)] {
            let screen = Rect { left, top, right: left + width, bottom: top + height };
            let (last_x, last_y) = (screen.right - 1, screen.bottom - 1);
            for level in [1.0, 1.003, 1.37, 2.0, 3.5, 20.0] {
                for cursor in [(left, top), (last_x, last_y), (left, last_y), (0, 0), (left + width / 2, top + height / 2)] {
                    let pieces = pieces(cursor, screen, level, 241);
                    let shown = |at: i32, cursor: i32| f64::from(cursor) + f64::from(at - cursor) / level;
                    for i in 0..=40 {
                        for j in 0..=40 {
                            let x = shown(left + (width - 1) * i / 40, cursor.0).floor() as i32;
                            let y = shown(top + (height - 1) * j / 40, cursor.1).floor() as i32;
                            let over = pieces.iter().filter(|p| (p.left..p.right).contains(&x) && (p.top..p.bottom).contains(&y));
                            assert_eq!(over.count(), 1, "({x}, {y}) with the cursor at {cursor:?}, {level}x");
                        }
                    }
                }
            }
        }
    }

    // Resizing a window this big means painting it again, which is what made the mouse stall.
    #[test]
    fn pieces_keep_their_size() {
        let screen = Rect { left: -3840, top: -671, right: 3840, bottom: 1489 };
        let sizes = |cursor, level| pieces(cursor, screen, level, 241).map(|p| (p.right - p.left, p.bottom - p.top));
        for level in [1.0, 1.01, 1.5, 7.3] {
            for cursor in [(-3840, -671), (17, 33), (3839, 1488)] {
                assert_eq!(sizes(cursor, level), sizes((0, 0), 1.0));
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
