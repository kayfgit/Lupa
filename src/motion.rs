//! Moves the zoom level and the spotlight's opacity towards their targets, quickly at first and then
//! settling. The target can change at any point (scrolling mid-animation) without a jump.

/// Time for about two thirds of the remaining distance.
const SETTLE_SECONDS: f64 = 0.045;
const LEVEL_TOLERANCE: f64 = 0.002;
const OPACITY_TOLERANCE: f64 = 0.01;

#[derive(Clone, Debug)]
pub struct Motion {
    pub level: f64,
    pub opacity: f64,
    pub target_level: f64,
    pub target_opacity: f64,
}

impl Default for Motion {
    fn default() -> Self {
        Self { level: 1.0, opacity: 0.0, target_level: 1.0, target_opacity: 0.0 }
    }
}

impl Motion {
    pub fn moving(&self) -> bool {
        self.level != self.target_level || self.opacity != self.target_opacity
    }

    pub fn step(&mut self, seconds: f64) {
        let part = 1.0 - (-seconds.max(0.0) / SETTLE_SECONDS).exp();
        // Zoom is multiplied rather than added, so each step looks equally big at any level.
        self.level *= (self.target_level / self.level).powf(part);
        self.opacity += (self.target_opacity - self.opacity) * part;
        if (self.level / self.target_level - 1.0).abs() < LEVEL_TOLERANCE {
            self.level = self.target_level;
        }
        if (self.opacity - self.target_opacity).abs() < OPACITY_TOLERANCE {
            self.opacity = self.target_opacity;
        }
    }

    pub fn finish(&mut self) {
        self.level = self.target_level;
        self.opacity = self.target_opacity;
    }
}

/// Windows shows desktop position (screen position / level + offset), both counted from the main
/// monitor's top-left corner, wherever the other monitors are. This offset keeps the cursor on screen
/// where it would be unzoomed, with everything around it magnified away from it.
pub fn view_offset(cursor: i32, level: f64) -> i32 {
    (f64::from(cursor) * (1.0 - 1.0 / level)).round_ties_even() as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    const FRAME: f64 = 1.0 / 60.0;

    fn towards(target_level: f64) -> Motion {
        Motion { target_level, ..Motion::default() }
    }

    #[test]
    fn reaches_its_target_quickly_without_overshooting() {
        let mut motion = Motion { target_opacity: 1.0, ..towards(2.0) };
        let mut previous = motion.level;
        let mut frames = 0;
        while motion.moving() {
            motion.step(FRAME);
            assert!((previous..=2.0).contains(&motion.level));
            previous = motion.level;
            frames += 1;
            assert!(frames < 30, "should settle within half a second");
        }
        assert_eq!((motion.level, motion.opacity), (2.0, 1.0));
    }

    #[test]
    fn looks_the_same_at_any_refresh_rate() {
        let (mut slow, mut fast) = (towards(8.0), towards(8.0));
        slow.step(FRAME);
        for _ in 0..4 {
            fast.step(FRAME / 4.0);
        }
        assert!((slow.level - fast.level).abs() < 1e-6);
    }

    #[test]
    fn changing_target_midway_continues_from_where_it_is() {
        let mut motion = towards(4.0);
        motion.step(FRAME);
        let midway = motion.level;
        motion.target_level = 1.0;
        assert_eq!(motion.level, midway);
        motion.step(FRAME);
        assert!((1.0..=midway).contains(&motion.level));
    }

    // Windows puts desktop position d at (d - offset) * level, counted from the main monitor's corner, so
    // positions on monitors to the left or above are negative.
    #[test]
    fn cursor_stays_in_place_on_any_monitor() {
        for (cursor, level) in [(300, 2.0), (3000, 3.5), (-1000, 2.0), (-1920, 20.0)] {
            let shown_at = f64::from(cursor - view_offset(cursor, level)) * level;
            assert!((shown_at - f64::from(cursor)).abs() <= level, "cursor {cursor} at {level}x");
        }
    }

    #[test]
    fn finish_jumps_to_the_end() {
        let mut motion = Motion { target_opacity: 1.0, ..towards(5.0) };
        motion.finish();
        assert!(!motion.moving());
    }
}
