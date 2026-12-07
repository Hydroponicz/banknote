// Stylized low-poly ocean.
// Displacement is a sum of Gerstner waves whose parameters are pushed every frame by Ocean.cs.
// Ocean.cs evaluates the exact same function on the CPU for buoyancy, so what you see is what floats.
//
// Geometry: nested square rings ("clipmap" levels). Every level has the same number of cells, each level's cells
// are twice as big, and every level snaps to its own lattice, so vertices never slide across the waves.
// Near a level's outer edge its odd vertices morph onto the next level's coarser lattice so the seams match.
shader_type spatial;
render_mode world_vertex_coords, cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

const int MAX_WAVES = 12;
const int WAVE_STRIDE = 8;
const int MAX_HULLS = 4;
const int HULL_STRIDE = 24;

// Per wave: dir.x, dir.y, k (wavenumber), amplitude, steepness (Q), phase, unused, unused
uniform int wave_count = 0;
uniform float wave_data[96];
// Per hull: 16 floats world->hull matrix (column major), then sternZ, bowTipZ, bowStartZ, halfBeam, top, bottom, -, -
uniform int hull_count = 0;
uniform float hull_data[96];

uniform vec3 deep_color : source_color = vec3(0.016, 0.075, 0.11);
uniform vec3 shallow_color : source_color = vec3(0.05, 0.25, 0.3);
uniform vec3 crest_color : source_color = vec3(0.2, 0.55, 0.5);
uniform vec3 foam_color : source_color = vec3(0.9, 0.94, 0.96);
uniform vec3 sky_color : source_color = vec3(0.55, 0.65, 0.75);
uniform vec3 sun_direction = vec3(0.3, 0.7, 0.4);
uniform float wave_height_ref = 1.0;
uniform float foam_amount : hint_range(0.0, 1.0) = 0.2;
uniform float foam_threshold = 0.75;
uniform float roughness_value : hint_range(0.0, 1.0) = 0.12;
uniform float rain_amount : hint_range(0.0, 1.0) = 0.0;
uniform float daylight : hint_range(0.0, 1.0) = 1.0;
uniform bool flat_shading = true;

// Per ring level, set by Ocean.cs (one material per level; instance uniforms crashed some Vulkan drivers).
uniform float level_cell = 1.0;
uniform float level_half = 60.0;
uniform vec4 inner_rect = vec4(0.0); // xmin, zmin, xmax, zmax covered by the finer level
uniform int debug_level = 0;

varying vec3 world_pos;
varying vec2 grid_xz;
varying float v_jacobian;
varying float v_height;

float hash21(vec2 p) {
	p = fract(p * vec2(123.34, 456.21));
	p += dot(p, p + 45.32);
	return fract(p.x * p.y);
}

float vnoise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
			mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x), u.y);
}

void vertex() {
	vec3 wp = VERTEX; // world space (world_vertex_coords)

	// Morph towards the next (2x coarser) lattice near this level's outer edge. Distance is measured from the
	// camera, which moves smoothly, so the morph never pops. morph reaches 1 before the edge.
	vec2 rel = abs(wp.xz - CAMERA_POSITION_WORLD.xz);
	float edge = max(rel.x, rel.y) / level_half;
	float morph = clamp((edge - 0.7) / 0.2, 0.0, 1.0);
	vec2 odd = step(vec2(level_cell), mod(wp.xz + 0.5 * level_cell, 2.0 * level_cell)) * level_cell;
	vec2 p = wp.xz - odd * morph;
	grid_xz = p;
	// Effective triangle size here; waves too short for it are dropped so nothing aliases.
	float spacing = level_cell * (1.0 + morph);

	vec3 disp = vec3(0.0);
	float nx = 0.0;
	float ny = 1.0;
	float nz = 0.0;
	float jac = 1.0;
	for (int i = 0; i < MAX_WAVES; i++) {
		if (i >= wave_count) {
			break;
		}
		int b = i * WAVE_STRIDE;
		vec2 d = vec2(wave_data[b], wave_data[b + 1]);
		float k = wave_data[b + 2];
		float a = wave_data[b + 3];
		float q = wave_data[b + 4];
		float ph = wave_data[b + 5];
		// Drop waves the local grid is too coarse to draw (needs ~5+ vertices per wavelength).
		// Aliased waves are what made the distant sea jump whenever the grid re-snapped to the camera.
		float wl = 6.2831853 / k;
		a *= 1.0 - smoothstep(wl / 6.0, wl / 3.5, spacing);
		float f = k * dot(d, p) - ph;
		float c = cos(f);
		float s = sin(f);
		disp.x += q * a * d.x * c;
		disp.z += q * a * d.y * c;
		disp.y += a * s;
		float wa = k * a;
		nx -= d.x * wa * c;
		nz -= d.y * wa * c;
		ny -= q * wa * s;
		jac -= q * wa * s;
	}
	vec3 base = vec3(p.x, wp.y, p.y);
	VERTEX = base + disp;
	world_pos = base + disp;
	v_jacobian = jac;
	v_height = disp.y;
	NORMAL = normalize(vec3(nx, ny, nz));
}

bool inside_hull(vec3 wp) {
	for (int h = 0; h < MAX_HULLS; h++) {
		if (h >= hull_count) {
			break;
		}
		int b = h * HULL_STRIDE;
		mat4 m = mat4(
				vec4(hull_data[b + 0], hull_data[b + 1], hull_data[b + 2], hull_data[b + 3]),
				vec4(hull_data[b + 4], hull_data[b + 5], hull_data[b + 6], hull_data[b + 7]),
				vec4(hull_data[b + 8], hull_data[b + 9], hull_data[b + 10], hull_data[b + 11]),
				vec4(hull_data[b + 12], hull_data[b + 13], hull_data[b + 14], hull_data[b + 15]));
		vec3 lp = (m * vec4(wp, 1.0)).xyz;
		float stern_z = hull_data[b + 16];
		float bow_tip = hull_data[b + 17];
		float bow_start = hull_data[b + 18];
		float half_beam = hull_data[b + 19];
		float top = hull_data[b + 20];
		float bottom = hull_data[b + 21];
		if (lp.z > stern_z || lp.z < bow_tip || lp.y > top || lp.y < bottom) {
			continue;
		}
		float w = half_beam;
		if (lp.z < bow_start) {
			w *= pow(clamp((lp.z - bow_tip) / (bow_start - bow_tip), 0.0, 1.0), 0.6);
		}
		if (abs(lp.x) < w) {
			return true;
		}
	}
	return false;
}

void fragment() {
	// The finer level already draws this area.
	if (inner_rect.z > inner_rect.x && grid_xz.x > inner_rect.x && grid_xz.x < inner_rect.z
			&& grid_xz.y > inner_rect.y && grid_xz.y < inner_rect.w) {
		discard;
	}
	if (inside_hull(world_pos)) {
		discard;
	}

	vec3 n;
	if (flat_shading) {
		n = normalize(cross(dFdx(VERTEX), dFdy(VERTEX)));
		if (dot(n, -VERTEX) < 0.0) {
			n = -n;
		}
	} else {
		n = normalize(NORMAL);
	}
	NORMAL = n;

	vec3 wn = normalize((INV_VIEW_MATRIX * vec4(n, 0.0)).xyz);
	vec3 to_cam = normalize(CAMERA_POSITION_WORLD - world_pos);
	bool below = CAMERA_POSITION_WORLD.y < world_pos.y;

	float h01 = clamp(v_height / max(wave_height_ref, 0.25) * 0.5 + 0.5, 0.0, 1.0);
	vec3 col = mix(deep_color, shallow_color, smoothstep(0.3, 0.95, h01));

	// Light glowing through thin crests when looking towards the sun.
	vec3 sun = normalize(sun_direction);
	float sss = pow(clamp(dot(-to_cam, sun) * 0.5 + 0.5, 0.0, 1.0), 3.0);
	sss *= smoothstep(0.45, 1.0, h01) * clamp(sun.y * 3.0, 0.0, 1.0);
	col += crest_color * sss * 0.7;

	// Fake sky reflection, stylized (Godot adds real reflections on top).
	float fres = pow(1.0 - clamp(abs(dot(wn, to_cam)), 0.0, 1.0), 4.0);
	col = mix(col, sky_color * 0.8, fres * 0.45);

	// Foam: compressed crests (Gerstner Jacobian) broken up with noise, plus wind whitecaps.
	float t = TIME;
	float fn = vnoise(world_pos.xz * 0.28 + vec2(t * 0.07, t * 0.05)) * 0.65
			+ vnoise(world_pos.xz * 1.1 - vec2(t * 0.11, 0.0)) * 0.35;
	float crest_foam = smoothstep(foam_threshold + 0.12, foam_threshold - 0.05, v_jacobian);
	float caps = smoothstep(0.62, 1.0, h01) * foam_amount;
	float foam = clamp(crest_foam * 0.9 + caps, 0.0, 1.0) * (0.45 + fn);
	foam = smoothstep(0.5, 0.58, foam); // crisp stylized edges
	col = mix(col, foam_color, foam);

	if (below) {
		col = mix(deep_color, shallow_color, 0.6) * 0.8;
	}

	if (debug_level > 0) {
		float hue = float(debug_level - 1) / 7.0;
		vec3 tint = clamp(abs(fract(hue + vec3(0.0, 0.667, 0.333)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
		col = mix(col, tint, 0.45);
	}
	ALBEDO = col * mix(0.35, 1.0, daylight);
	ROUGHNESS = mix(roughness_value, 0.55, max(foam, rain_amount * 0.6));
	SPECULAR = 0.5;
	METALLIC = 0.0;
}
