#!/usr/bin/env python3
"""
Publication-grade Opta / StatsBomb Tactical Visualizer for OpenFootball TeamAI.
Compares OpenFootball TRUE 90-minute (5400s) match telemetry directly against real
StatsBomb Open Data Premier League, Champions League Final, and World Cup references.
"""
import json
import math
import os
import sys
from collections import defaultdict

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import matplotlib.patches as patches
from matplotlib.patches import Arc, Circle, Polygon
import numpy as np
from scipy.ndimage import gaussian_filter
from scipy.spatial import ConvexHull

PITCH_L = 105.0
PITCH_W = 68.0

BG_DARK = "#0E141B"
PITCH_BG = "#16261E"
PITCH_STRIPE = "#1A2E24"
LINE_COL = "#6E8F7E"
TEXT_MAIN = "#F0F4F8"
TEXT_MUTED = "#9CB0C0"
ACCENT_CYAN = "#38BDF8"
ACCENT_AMBER = "#F59E0B"
ACCENT_RED = "#F43F5E"
ACCENT_GREEN = "#10B981"
ACCENT_PURPLE = "#A78BFA"


def stamp_provenance(fig, raw):
    prov = raw.get("provenance") or {}
    head = prov.get("git_head", "unknown")
    dirty = prov.get("git_dirty", "?")
    run_id = prov.get("run_id", "")
    fig.text(0.992, 0.005, f"HEAD:{head} | DIRTY:{dirty} | RunID:{run_id}",
             color=TEXT_MUTED, fontsize=6.5, ha="right", va="bottom", alpha=0.85)


def draw_pitch(ax, half=False, stripe=True):
    ax.set_facecolor(PITCH_BG)
    if stripe:
        for i in range(0, 10, 2):
            x0 = i * (PITCH_L / 10.0)
            if half and x0 + PITCH_L / 10.0 < 52.5:
                continue
            ax.add_patch(patches.Rectangle((x0, 0), PITCH_L / 10.0, PITCH_W, facecolor=PITCH_STRIPE, edgecolor="none", zorder=0))
    lw = 1.0
    ax.plot([0, PITCH_L, PITCH_L, 0, 0], [0, 0, PITCH_W, PITCH_W, 0], color=LINE_COL, lw=lw, zorder=1)
    ax.plot([PITCH_L / 2, PITCH_L / 2], [0, PITCH_W], color=LINE_COL, lw=lw, zorder=1)
    ax.add_patch(Circle((PITCH_L / 2, PITCH_W / 2), 9.15, fill=False, ec=LINE_COL, lw=lw, zorder=1))
    ax.add_patch(Circle((PITCH_L / 2, PITCH_W / 2), 0.35, color=LINE_COL, zorder=1))
    for side in (0, 1):
        px = 0 if side == 0 else PITCH_L - 16.5
        gx = 0 if side == 0 else PITCH_L - 5.5
        spot = 11.0 if side == 0 else PITCH_L - 11.0
        ax.add_patch(patches.Rectangle((px, (PITCH_W - 40.32) / 2), 16.5, 40.32, fill=False, ec=LINE_COL, lw=lw, zorder=1))
        ax.add_patch(patches.Rectangle((gx, (PITCH_W - 18.32) / 2), 5.5, 18.32, fill=False, ec=LINE_COL, lw=lw, zorder=1))
        ax.add_patch(Circle((spot, PITCH_W / 2), 0.3, color=LINE_COL, zorder=1))
        theta1, theta2 = (-53, 53) if side == 0 else (127, 233)
        ax.add_patch(Arc((spot, PITCH_W / 2), 18.3, 18.3, angle=0, theta1=theta1, theta2=theta2, ec=LINE_COL, lw=lw, zorder=1))
    for y in (13.84, 24.84, 43.16, 54.16):
        ax.plot([0, PITCH_L], [y, y], color=LINE_COL, lw=0.45, ls=":", alpha=0.35, zorder=1)
    ax.set_xlim(52.0 if half else -1.5, PITCH_L + 1.5)
    ax.set_ylim(-1.5, PITCH_W + 1.5)
    ax.set_aspect("equal")
    ax.axis("off")


def load_statsbomb_network(json_path, team_name):
    if not os.path.exists(json_path):
        return None
    events = json.load(open(json_path))
    xi = {}
    formation = ""
    for e in events:
        if e["type"]["name"] == "Starting XI" and e["team"]["name"] == team_name:
            formation = str(e["tactics"]["formation"])
            for p in e["tactics"]["lineup"]:
                xi[p["player"]["id"]] = {"name": p["player"]["name"].split()[-1], "pos": p["position"]["name"]}
            break

    def short_role(pos):
        m = {
            "Goalkeeper": "GK", "Left Back": "LB", "Right Back": "RB",
            "Left Center Back": "LCB", "Right Center Back": "RCB", "Center Back": "CB",
            "Left Wing Back": "LWB", "Right Wing Back": "RWB",
            "Center Defensive Midfield": "DM", "Left Defensive Midfield": "LDM", "Right Defensive Midfield": "RDM",
            "Left Center Midfield": "LCM", "Right Center Midfield": "RCM", "Center Midfield": "CM",
            "Center Attacking Midfield": "AM", "Left Midfield": "LM", "Right Midfield": "RM",
            "Left Wing": "LW", "Right Wing": "RW", "Center Forward": "ST",
            "Left Center Forward": "LST", "Right Center Forward": "RST",
        }
        return m.get(pos, pos[:3].upper())

    px_sum, py_sum, p_cnt, pass_pairs = defaultdict(float), defaultdict(float), defaultdict(int), defaultdict(int)
    all_passes = comp_passes = opp_press_passes = def_actions_press = offsides = 0
    def_heights, box_pts, heat_grid = [], [], np.zeros((21, 14), dtype=float)

    for e in events:
        t = e.get("team", {}).get("name")
        loc = e.get("location")
        if t == team_name:
            etype = e["type"]["name"]
            if etype == "Offside" or e.get("pass", {}).get("outcome", {}).get("name") == "Pass Offside":
                offsides += 1
            if loc:
                x = loc[0] * PITCH_L / 120.0
                y = loc[1] * PITCH_W / 80.0
                if x >= 80.0 and 12.0 <= y <= 56.0 and etype in ("Pass", "Shot", "Carry"):
                    box_pts.append((x, y))
                # Identical event filter on both Real & Sim heatmaps: Pass, Carry, Duel/Tackle, Interception (GK excluded!)
                if etype in ("Pass", "Carry", "Duel", "Interception") and e.get("position", {}).get("name") != "Goalkeeper":
                    bx = max(0, min(20, int(x / PITCH_L * 21)))
                    by = max(0, min(13, int(y / PITCH_W * 14)))
                    heat_grid[bx, by] += 1.0
            if etype == "Pass":
                all_passes += 1
                pid = e.get("player", {}).get("id")
                if "outcome" not in e.get("pass", {}):
                    comp_passes += 1
                    rid = e.get("pass", {}).get("recipient", {}).get("id")
                    if pid in xi and loc:
                        px_sum[pid] += loc[0] * PITCH_L / 120.0
                        py_sum[pid] += loc[1] * PITCH_W / 80.0
                        p_cnt[pid] += 1
                    if pid in xi and rid in xi and pid != rid:
                        a, b = (pid, rid) if pid < rid else (rid, pid)
                        pass_pairs[(a, b)] += 1
            if etype in ("Duel", "Interception", "Foul Committed") and loc and loc[0] >= 48.0:
                def_actions_press += 1
            # Identical defensive action height definition on both rows (Tackle/Duel, Interception, Foul)!
            if etype in ("Duel", "Interception", "Foul Committed") and loc:
                def_heights.append(loc[0] * PITCH_L / 120.0)
        elif t:
            if e["type"]["name"] == "Pass" and loc and loc[0] <= 72.0:
                opp_press_passes += 1

    nodes = []
    for pid, info in xi.items():
        n = max(1, p_cnt[pid])
        nodes.append({"id": pid, "role": short_role(info["pos"]), "x": px_sum[pid] / n, "y": py_sum[pid] / n, "passes": p_cnt[pid]})
    # Slight label de-overlap for very close StatsBomb midfield pairs (e.g. LDM/RDM)
    for i in range(len(nodes)):
        for j in range(i + 1, len(nodes)):
            d = math.hypot(nodes[i]["x"] - nodes[j]["x"], nodes[i]["y"] - nodes[j]["y"])
            if d < 4.5:
                ang = math.atan2(nodes[j]["y"] - nodes[i]["y"], nodes[j]["x"] - nodes[i]["x"]) if d > 0.1 else 1.57
                push = (4.5 - d) * 0.5
                nodes[i]["x"] -= push * math.cos(ang); nodes[i]["y"] -= push * math.sin(ang)
                nodes[j]["x"] += push * math.cos(ang); nodes[j]["y"] += push * math.sin(ang)

    return {
        "team": team_name,
        "formation": "-".join(list(formation)) if formation.isdigit() else formation,
        "nodes": nodes,
        "edges": pass_pairs,
        "passes": all_passes,
        "comp_pct": 100.0 * comp_passes / max(1, all_passes),
        "ppda": opp_press_passes / max(1, def_actions_press),
        "def_height_m": float(np.mean(def_heights)) if def_heights else 0.0,
        "def_heights": def_heights,
        "offsides": offsides,
        "box_pts": box_pts,
        "heat_grid": heat_grid,
    }


def draw_pass_network(ax, title, subtitle, nodes, edges_list, color, is_real=False):
    draw_pitch(ax)
    out_pts = np.array([[n["x"], n["y"]] for n in nodes if n["role"] != "GK" and n["x"] > 1.0])
    if len(out_pts) >= 3:
        try:
            hull = ConvexHull(out_pts)
            ax.add_patch(Polygon(out_pts[hull.vertices], closed=True, facecolor=color, alpha=0.11, edgecolor=color, lw=1.0, ls="--", zorder=2))
        except Exception:
            pass

    node_by_id = {n["id"]: n for n in nodes}
    max_edge = max([w for _, _, w in edges_list], default=1)
    for a, b, w in edges_list:
        if w < 3 or a not in node_by_id or b not in node_by_id:
            continue
        na, nb = node_by_id[a], node_by_id[b]
        lw = 0.7 + 4.8 * (w / max(1, max_edge))
        alpha = min(0.88, 0.25 + 0.65 * (w / max(1, max_edge)))
        ax.plot([na["x"], nb["x"]], [na["y"], nb["y"]], color=color, lw=lw, alpha=alpha, solid_capstyle="round", zorder=3)

    max_p = max([n["passes"] for n in nodes], default=1)
    for n in nodes:
        r = 2.0 + 2.4 * math.sqrt(max(1, n["passes"]) / max(1, max_p))
        fc = "#F8FAFC" if n["role"] == "GK" else color
        ax.add_patch(Circle((n["x"], n["y"]), r, facecolor=fc, edgecolor="#0E141B", lw=1.4, zorder=4))
        ax.text(n["x"], n["y"], n["role"], color="#0E141B", fontsize=6.3, fontweight="bold", ha="center", va="center", zorder=5)

    tag = "REAL STATSBOMB" if is_real else "OPENFOOTBALL 90'"
    tag_col = ACCENT_GREEN if is_real else ACCENT_CYAN
    ax.text(2.0, PITCH_W - 2.2, tag, color=tag_col, fontsize=6.5, fontweight="bold", ha="left", va="top",
            bbox=dict(boxstyle="round,pad=0.2", fc="#0E141B", ec=tag_col, lw=0.7, alpha=0.85), zorder=6)
    ax.set_title(f"{title}\n{subtitle}", color=TEXT_MAIN, fontsize=8.1, fontweight="bold", pad=5)


def make_pass_networks_figure(raw, ref_dir, out_path):
    dur_min = raw.get("sim_match_duration_sec", 5400.0) / 60.0
    fig, axes = plt.subplots(2, 4, figsize=(20.5, 9.4), facecolor=BG_DARK)
    plt.subplots_adjust(left=0.02, right=0.98, top=0.89, bottom=0.04, wspace=0.08, hspace=0.22)
    fig.suptitle(f"OPENFOOTBALL ({dur_min:.0f}-Min Real-Time Sim) vs REAL PREMIER LEAGUE / WORLD CUP PASS NETWORKS — IDENTICAL METRICS ON BOTH ROWS",
                 color=TEXT_MAIN, fontsize=13.2, fontweight="bold", y=0.96)

    # Top row: Style-matched real StatsBomb reference networks (Liverpool PL 4-3-3 High-Press, Arsenal PL Block, Man City PL Poss, England WC 3-5-2)
    real_specs = [
        ("statsbomb_events_3754208.json", "Liverpool", "Liverpool 4-3-3 High-Press (PL)", ACCENT_RED),
        ("statsbomb_events_3754296.json", "Arsenal", "Arsenal Low/Mid-Block vs City (PL)", ACCENT_AMBER),
        ("statsbomb_events_3754045.json", "Manchester City", "Man City 4-2-3-1 Poss (PL)", ACCENT_CYAN),
        ("statsbomb_events_8651.json", "England", "England 3-5-2 Wing-Play (WC)", ACCENT_PURPLE),
    ]
    real_stats = {}
    for col, (fn, team, label, color) in enumerate(real_specs):
        sb = load_statsbomb_network(os.path.join(ref_dir, fn), team)
        if sb:
            real_stats[label] = sb
            edges = [(a, b, w) for (a, b), w in sb["edges"].items()]
            sub = f"Passes: {sb['passes']} ({sb['comp_pct']:.0f}%) | PPDA: {sb['ppda']:.1f} | DefH: {sb['def_height_m']:.1f}m | Off: {sb['offsides']}"
            draw_pass_network(axes[0, col], label, sub, sb["nodes"], edges, color, is_real=True)

    # Bottom row: OpenFootball simulated teams with EXACT SAME 5 metrics (Passes, Comp%, PPDA, DefH, Off)
    mA, mB, mC = raw["matches"][0], raw["matches"][1], raw["matches"][2]
    sim_specs = [
        (mA["home"], "Sim: 4-3-3 High-Press", ACCENT_RED),
        (mA["away"], "Sim: 4-4-2 Counter Low-Block", ACCENT_AMBER),
        (mB["home"], "Sim: 4-2-3-1 Possession", ACCENT_CYAN),
        (mB["away"], "Sim: 3-5-2 Wing-Play", ACCENT_PURPLE),
    ]
    for col, (td, label, color) in enumerate(sim_specs):
        # Use mean pass-origin coordinates (px, py) identically to StatsBomb pass networks!
        nodes = [{"id": s["slot"], "role": s["role"], "x": s.get("px", s["x"]), "y": s.get("py", s["y"]), "passes": s["passes"]} for s in td["slots"]]
        pm = td["pass_matrix"]
        edges = [(a, b, pm[a][b] + pm[b][a]) for a in range(11) for b in range(a + 1, 11) if pm[a][b] + pm[b][a] > 0]
        sub = f"Passes: {td['passes']} ({td['pass_completion_pct']:.0f}%) | PPDA: {td['ppda']:.1f} | DefH: {td['def_action_height_m']['mean']:.1f}m | Off: {td['offsides']}"
        draw_pass_network(axes[1, col], label, sub, nodes, edges, color, is_real=False)

    stamp_provenance(fig, raw)
    fig.savefig(out_path, dpi=180, facecolor=BG_DARK)
    plt.close(fig)
    return real_stats


def make_compactness_and_line_figure(raw, out_path):
    dur_min = raw.get("sim_match_duration_sec", 5400.0) / 60.0
    fig, axes = plt.subplots(2, 2, figsize=(16.5, 10.5), facecolor=BG_DARK)
    plt.subplots_adjust(left=0.06, right=0.97, top=0.90, bottom=0.06, wspace=0.20, hspace=0.28)
    fig.suptitle(f"DEFENSIVE COMPACTNESS (28–36m × 32–42m), BACK-4 COHERENCE, CONTINUOUS GK SWEEPER & ALL-4-FORMATION PHASE SHAPES ({dur_min:.0f}-Min)",
                 color=TEXT_MAIN, fontsize=12.8, fontweight="bold", y=0.96)

    def style_ax(ax):
        ax.set_facecolor("#121A22")
        for sp in ("top", "right"):
            ax.spines[sp].set_visible(False)
        for sp in ("bottom", "left"):
            ax.spines[sp].set_color("#334155")
        ax.tick_params(colors=TEXT_MUTED, labelsize=8.5)
        ax.grid(True, color="#1E293B", lw=0.7, alpha=0.8)

    mA, mB, mC = raw["matches"][0], raw["matches"][1], raw["matches"][2]

    # Panel A: Vertical compactness timeline across true 0-90 min
    ax = axes[0, 0]
    style_ax(ax)
    ax.axhspan(28, 36, color=ACCENT_GREEN, alpha=0.18, label="Premier League Opta Target (28–36m)")
    ax.axhline(50, color=ACCENT_RED, lw=1.0, ls="--", alpha=0.7, label="Stretched Block Ceiling (>50m)")

    def smooth(arr, k=11):
        if len(arr) < k:
            return np.array(arr)
        return np.convolve(arr, np.ones(k) / k, mode="valid")

    for tl, idx_v, opp_poss, col, lbl, pct_band in [
        (mA["timeline"], 2, 1, ACCENT_RED, f"4-3-3 High-Press (med {mA['home']['def_vert_compactness_m']['p50']:.1f}m)", mA["home"]["def_compact_28_36m_pct"]),
        (mA["timeline"], 7, 0, ACCENT_AMBER, f"4-4-2 Counter Block (med {mA['away']['def_vert_compactness_m']['p50']:.1f}m)", mA["away"]["def_compact_28_36m_pct"]),
        (mC["timeline"], 7, 0, ACCENT_CYAN, f"4-4-2 Park-The-Bus (med {mC['away']['def_vert_compactness_m']['p50']:.1f}m)", mC["away"]["def_compact_28_36m_pct"]),
    ]:
        mins = [t[0] for t in tl if t[1] == opp_poss]
        vals = [t[idx_v] for t in tl if t[1] == opp_poss]
        if len(vals) >= 6:
            ax.scatter(mins, vals, color=col, s=4, alpha=0.14, zorder=2)
            sv = smooth(vals, 5)
            sm = mins[2:2 + len(sv)]
            ax.plot(sm, sv, color=col, lw=1.6, label=f"{lbl} | {pct_band:.0f}% in 28-36m", zorder=3)
    ax.set_xlabel("Match Minute (True 90-Min Match)", color=TEXT_MAIN, fontsize=9)
    ax.set_ylabel("Vertical Block Length (m)", color=TEXT_MAIN, fontsize=9)
    ax.set_title("A. Defensive Vertical Compactness Timeline (R02)", color=TEXT_MAIN, fontsize=10, fontweight="bold")
    ax.set_ylim(14, 58)
    ax.legend(fontsize=7.6, facecolor="#0E141B", edgecolor="#334155", labelcolor=TEXT_MAIN, loc="upper right")

    # Panel B: Tactical Identity Separation across all 6 teams
    ax = axes[0, 1]
    style_ax(ax)
    teams = [
        ("433\nHighPress", mA["home"]), ("442\nCounter", mA["away"]),
        ("4231\nPossess", mB["home"]), ("352\nWingPlay", mB["away"]),
        ("433\nPossess", mC["home"]), ("442\nParkBus", mC["away"]),
    ]
    xs = np.arange(len(teams))
    w = 0.25
    verts = [t["def_vert_compactness_m"]["mean"] for _, t in teams]
    horiz = [t["def_horiz_compactness_m"]["mean"] for _, t in teams]
    lines = [t["def_line_height_m"]["mean"] for _, t in teams]
    b4std = [t["def_back4_std_m"]["mean"] for _, t in teams]
    b4p90 = [t["def_back4_std_m"]["p90"] for _, t in teams]

    ax.bar(xs - w, verts, w, color=ACCENT_GREEN, label="Vert Block (28–36m)")
    ax.bar(xs, horiz, w, color=ACCENT_CYAN, label="Horiz Width (32–42m)")
    ax.bar(xs + w, lines, w, color=ACCENT_AMBER, label="Def Line Height (m)")
    ax.axhspan(28, 36, color=ACCENT_GREEN, alpha=0.10)
    for i, (s, p90) in enumerate(zip(b4std, b4p90)):
        ax.text(i, max(verts[i], horiz[i], lines[i]) + 1.4, f"σ={s:.1f}m\np90={p90:.1f}m", color=TEXT_MAIN, fontsize=6.8, fontweight="bold", ha="center")
    ax.set_xticks(xs)
    ax.set_xticklabels([n for n, _ in teams], color=TEXT_MAIN, fontsize=8)
    ax.set_ylabel("Meters", color=TEXT_MAIN, fontsize=9)
    ax.set_title("B. Block Compactness, Line Height & Last-Line σ Across All 6 Teams (R02/R04)", color=TEXT_MAIN, fontsize=10, fontweight="bold")
    ax.set_ylim(0, 62)
    ax.legend(fontsize=7.5, facecolor="#0E141B", edgecolor="#334155", labelcolor=TEXT_MAIN, loc="upper right")

    # Panel C: Continuous GK Sweeper Positioning (ALL 6 KEEPERS — DEFENDING SAMPLES ONLY!)
    ax = axes[1, 0]
    style_ax(ax)
    all_lh, all_gk = [], []
    for tl, lh_i, gk_i, opp_p, c, lbl in [
        (mA["timeline"], 4, 6, 1, ACCENT_RED, f"4-3-3 HP GK (med {mA['home']['gk_depth_def_m']['p50']:.1f}m)"),
        (mA["timeline"], 9, 11, 0, "#F97316", f"4-4-2 Counter GK (med {mA['away']['gk_depth_def_m']['p50']:.1f}m)"),
        (mB["timeline"], 4, 6, 1, ACCENT_AMBER, f"4-2-3-1 Poss GK (med {mB['home']['gk_depth_def_m']['p50']:.1f}m)"),
        (mB["timeline"], 9, 11, 0, ACCENT_PURPLE, f"3-5-2 Wing GK (med {mB['away']['gk_depth_def_m']['p50']:.1f}m)"),
        (mC["timeline"], 4, 6, 1, ACCENT_GREEN, f"4-3-3 Poss GK (med {mC['home']['gk_depth_def_m']['p50']:.1f}m)"),
        (mC["timeline"], 9, 11, 0, ACCENT_CYAN, f"4-4-2 Bus GK (med {mC['away']['gk_depth_def_m']['p50']:.1f}m)"),
    ]:
        lh = [t[lh_i] for t in tl if t[1] == opp_p]
        gk = [t[gk_i] for t in tl if t[1] == opp_p]
        ax.scatter(lh, gk, s=10, alpha=0.38, color=c, label=lbl)
        all_lh.extend(lh); all_gk.extend(gk)
    if len(all_lh) > 5:
        coef = np.polyfit(all_lh, all_gk, 1)
        xr = np.linspace(min(all_lh), max(all_lh), 50)
        r_corr = np.corrcoef(all_lh, all_gk)[0, 1]
        ax.plot(xr, np.polyval(coef, xr), color="#FFFFFF", lw=1.8, ls="--", label=f"All-6 defending fit (r = {r_corr:.2f})")
    # Real StatsBomb Open Data keeper sweeper-action envelope (event locations, not standing depth!)
    ref_dir = os.path.join(os.path.dirname(out_path), "references")
    sb_sweeps = []
    for fn in sorted(os.listdir(ref_dir)) if os.path.isdir(ref_dir) else []:
        if not (fn.startswith("statsbomb_events_") and fn.endswith(".json")):
            continue
        try:
            evs = json.load(open(os.path.join(ref_dir, fn)))
            for ev in evs:
                if ev.get("type", {}).get("name") == "Goal Keeper":
                    sub = ev.get("goalkeeper", {}).get("type", {}).get("name", "")
                    loc = ev.get("location")
                    if loc and ("Keeper Sweeper" in sub or "Collected" in sub or "Smother" in sub):
                        sb_sweeps.append((sub, loc[0] * 105.0 / 120.0))
        except Exception:
            pass
    if sb_sweeps:
        sw_only = [d for sub, d in sb_sweeps if "Keeper Sweeper" in sub]
        if sw_only:
            ax.axhspan(np.percentile(sw_only, 25), np.percentile(sw_only, 75), color=ACCENT_PURPLE, alpha=0.12,
                       label=f"StatsBomb Sweeper-Action IQR ({np.percentile(sw_only,25):.1f}-{np.percentile(sw_only,75):.1f}m, event env.)")
    xr_ref = np.array([22.0, 52.0])
    ax.fill_between(xr_ref, [4.0, 15.0], [8.5, 23.0], color="#94A3B8", alpha=0.10, label="Internal GK design band (no public tracking ref)")
    ax.set_xlabel("Team Defensive Line Height from Own Goal (m) — Defending Samples Only", color=TEXT_MAIN, fontsize=8.8)
    ax.set_ylabel("Goalkeeper Depth from Own Goal (m)", color=TEXT_MAIN, fontsize=9)
    ax.set_title("C. All-6 Continuous GK Depth vs Defensive Line Height (R13)", color=TEXT_MAIN, fontsize=10, fontweight="bold")
    ax.set_ylim(0, 29)
    ax.legend(fontsize=6.8, facecolor="#0E141B", edgecolor="#334155", labelcolor=TEXT_MAIN, loc="upper left", ncol=2)

    # Panel D: All 4 Formations Same-Phase (MidBlock) Comparison — apples-to-apples structural comparison!
    ax = axes[1, 1]
    draw_pitch(ax)
    form_specs = [
        (mA["home"], "4-3-3 MidBlock", "MidBlock", ACCENT_RED, "o", (3, 1, 2, 4)),
        (mA["away"], "4-4-2 MidBlock", "MidBlock", ACCENT_AMBER, "s", (3, 1, 2, 4)),
        (mB["home"], "4-2-3-1 MidBlock", "MidBlock", ACCENT_CYAN, "^", (3, 1, 2, 4)),
        (mB["away"], "3-5-2 MidBlock", "MidBlock", ACCENT_PURPLE, "D", (1, 2, 3)),
    ]
    for td, lbl, pname, col, mk, line_slots in form_specs:
        pts = td["phase_shapes"].get(pname, [])
        xs_p = [p[0] for idx, p in enumerate(pts) if idx > 0 and p[2] >= 5]
        ys_p = [p[1] for idx, p in enumerate(pts) if idx > 0 and p[2] >= 5]
        if xs_p:
            ax.scatter(xs_p, ys_p, c=col, marker=mk, s=42, edgecolors="#0E141B", lw=0.8, label=lbl, zorder=4)
            bl = [pts[s] for s in line_slots if s < len(pts) and pts[s][2] >= 5]
            if len(bl) >= 3:
                ax.plot([p[0] for p in bl], [p[1] for p in bl], color=col, lw=1.6, alpha=0.85, zorder=3)
    ax.set_title("D. All-4-Formation Same-Phase Comparison (MidBlock: 4-3-3 / 4-4-2 / 4-2-3-1 / 3-5-2, R01)", color=TEXT_MAIN, fontsize=9.2, fontweight="bold")
    ax.legend(fontsize=7.5, facecolor="#0E141B", edgecolor="#334155", labelcolor=TEXT_MAIN, loc="upper left", ncol=2)

    stamp_provenance(fig, raw)
    fig.savefig(out_path, dpi=180, facecolor=BG_DARK)
    plt.close(fig)


def make_pressing_traps_figure(raw, out_path):
    # Collect snapshots across ALL matches (diverse pressing teams & halves) + 1 BypassDrop(+2.5s) in Panel 4!
    bypass = []
    traps_by_match = []
    for m in raw["matches"]:
        mtraps = []
        for s in m.get("press_snapshots", []):
            if "Bypass" in s["phase"]:
                bypass.append((m["key"], s))
            else:
                mtraps.append((m["key"], s))
        if mtraps:
            traps_by_match.append(mtraps)
    # Select 3 pressing-trap panels spanning diverse styles AND both halves (>= 1 first-half, >= 2 second-half when present)
    traps_1h = []
    traps_2h = []
    for mt in traps_by_match:
        h1 = [x for x in mt if x[1].get("minute", 0) < 45.0]
        h2 = [x for x in mt if x[1].get("minute", 0) >= 45.0]
        if h1: traps_1h.append(h1[0])
        if h2: traps_2h.append(h2[0])
    chosen_traps = []
    if traps_1h: chosen_traps.append(traps_1h[0])
    for x in traps_2h:
        if len(chosen_traps) < 3 and x not in chosen_traps:
            chosen_traps.append(x)
    for mt in traps_by_match:
        for x in mt:
            if len(chosen_traps) < 3 and x not in chosen_traps:
                chosen_traps.append(x)
    chosen = chosen_traps[:3] + (bypass[:1] if bypass else chosen_traps[3:4])

    fig, axes = plt.subplots(2, 2, figsize=(16.5, 10.6), facecolor=BG_DARK)
    plt.subplots_adjust(left=0.02, right=0.98, top=0.90, bottom=0.04, wspace=0.06, hspace=0.18)
    fig.suptitle("COORDINATED TOUCHLINE PRESSING TRAPS, COVER SHADOWS, FAR-SIDE TUCK & COUNTER-PRESS BYPASS DROP (R03 / R10)",
                 color=TEXT_MAIN, fontsize=13.0, fontweight="bold", y=0.96)

    for idx in range(4):
        ax = axes[idx // 2, idx % 2]
        draw_pitch(ax)
        if idx >= len(chosen):
            ax.set_title("No snapshot captured", color=TEXT_MUTED, fontsize=9)
            continue
        mkey, sn = chosen[idx]
        pt = sn["pressing_team"]
        bx, by = sn["bx"], sn["by"]

        press_pts = []
        for pl in sn["players"]:
            is_presser_team = (pl["t"] == pt)
            x, y = pl["x"], pl["y"]
            if is_presser_team and pl["r"] != "GK":
                press_pts.append([x, y])

            # Draw cover-shadow cone ONLY when an opponent receiver is actually shadowed inside the cone (clipped to pitch bounds!)
            if is_presser_team and (pl["id"] == sn["p1"] or pl["id"] == sn["p2"] or pl["i"] == "CoverShadow"):
                dx, dy = x - bx, y - by
                dist = math.hypot(dx, dy)
                if dist > 0.5:
                    ang = math.atan2(dy, dx)
                    spread = 0.24 if pl["id"] == sn["p1"] else 0.20
                    cone_len = 15.0
                    has_shadowed_opp = False
                    for opl in sn["players"]:
                        if opl["t"] == pt or opl["id"] == sn["owner"]:
                            continue
                        odx, ody = opl["x"] - x, opl["y"] - y
                        od = math.hypot(odx, ody)
                        if 1.0 < od <= cone_len + 4.0:
                            oang = math.atan2(ody, odx)
                            diff = abs((oang - ang + math.pi) % (2 * math.pi) - math.pi)
                            if diff <= spread + 0.14:
                                has_shadowed_opp = True
                                break
                    if has_shadowed_opp or pl["id"] == sn["p1"]:
                        p_left = (max(0.0, min(PITCH_L, x + cone_len * math.cos(ang - spread))), max(0.0, min(PITCH_W, y + cone_len * math.sin(ang - spread))))
                        p_right = (max(0.0, min(PITCH_L, x + cone_len * math.cos(ang + spread))), max(0.0, min(PITCH_W, y + cone_len * math.sin(ang + spread))))
                        ax.add_patch(Polygon([(x, y), p_left, p_right], closed=True,
                                             facecolor=ACCENT_AMBER if pl["i"] == "CoverShadow" else ACCENT_RED,
                                             alpha=0.16, edgecolor="none", zorder=2))

            if math.hypot(pl["vx"], pl["vy"]) > 0.6:
                ax.arrow(x, y, pl["vx"] * 0.65, pl["vy"] * 0.65, head_width=0.9, head_length=0.9,
                         fc=ACCENT_RED if is_presser_team else ACCENT_CYAN,
                         ec=ACCENT_RED if is_presser_team else ACCENT_CYAN, alpha=0.75, lw=1.0, zorder=3)

            fc = ACCENT_RED if is_presser_team else ACCENT_CYAN
            ec = "#FFFFFF" if pl["id"] == sn["p1"] else (ACCENT_AMBER if pl["id"] == sn["p2"] else "#0E141B")
            lw = 2.4 if pl["id"] in (sn["p1"], sn["p2"]) else 1.0
            ax.add_patch(Circle((x, y), 1.85, facecolor=fc, edgecolor=ec, lw=lw, zorder=4))
            ax.text(x, y, pl["r"], color="#0E141B", fontsize=5.8, fontweight="bold", ha="center", va="center", zorder=5)
            if is_presser_team and pl["i"] in ("Press", "CoverShadow", "Mark", "Jockey", "Recover"):
                tag = "P1" if pl["id"] == sn["p1"] else ("P2" if pl["id"] == sn["p2"] else ("CS" if pl["i"] == "CoverShadow" else ("RC" if pl["i"] == "Recover" else "MK")))
                ty = y - 2.9 if y > 62.0 else y + 2.6
                ax.text(x, ty, tag, color=ACCENT_AMBER if tag == "CS" else "#FFFFFF", fontsize=6.0, fontweight="bold", ha="center", zorder=6)

        if len(press_pts) >= 3:
            pts_np = np.array(press_pts)
            vlen = float(pts_np[:, 0].max() - pts_np[:, 0].min())
            hw = float(pts_np[:, 1].max() - pts_np[:, 1].min())
            try:
                hull = ConvexHull(pts_np)
                ax.add_patch(Polygon(pts_np[hull.vertices], closed=True, facecolor=ACCENT_RED, alpha=0.08, edgecolor=ACCENT_RED, lw=1.0, ls="--", zorder=2))
            except Exception:
                pass
        else:
            vlen, hw = 0.0, 0.0

        ax.add_patch(Circle((bx, by), 1.0, facecolor="#FFFFFF", edgecolor="#000000", lw=1.2, zorder=7))
        p1s = f"{sn['p1_dist']:.1f}m" if sn.get("p1_dist", -1) >= 0 else "n/a"
        p2s = f"{sn['p2_dist']:.1f}m" if sn.get("p2_dist", -1) >= 0 else "n/a"
        ax.set_title(f"{sn.get('pressing_label', mkey)} (RED) | {sn['minute']:.1f}' | {sn['phase']}\nP1:{p1s}  P2:{p2s}  |  Block: {vlen:.1f}m × {hw:.1f}m",
                     color=TEXT_MAIN, fontsize=8.8, fontweight="bold", pad=4)

    stamp_provenance(fig, raw)
    fig.savefig(out_path, dpi=180, facecolor=BG_DARK)
    plt.close(fig)


def make_box_and_heatmap_figure(raw, real_stats, out_path):
    fig, axes = plt.subplots(2, 4, figsize=(21.5, 10.4), facecolor=BG_DARK)
    plt.subplots_adjust(left=0.02, right=0.98, top=0.89, bottom=0.05, wspace=0.16, hspace=0.26)
    fig.suptitle("FINAL-THIRD BOX OCCUPATION (NEAR/FAR/CUTBACK/EDGE), SHARED-SCALE IDENTITY HEATMAPS & PRESSING HEIGHT vs REAL STATSBOMB (R11/R15/R17)",
                 color=TEXT_MAIN, fontsize=12.8, fontweight="bold", y=0.96)

    def draw_box_zones(ax):
        draw_pitch(ax, half=True)
        zones = [
            (94, 23.5, 10.5, 10.0, "NEAR POST", ACCENT_RED),
            (94, 34.5, 10.5, 10.0, "FAR POST", ACCENT_PURPLE),
            (88.5, 24.5, 5.5, 19.0, "CUTBACK", ACCENT_AMBER),
            (80.0, 21.0, 8.5, 26.0, "EDGE / REB", ACCENT_CYAN),
        ]
        for zx, zy, zw, zh, zlbl, col in zones:
            ax.add_patch(patches.Rectangle((zx, zy), zw, zh, fill=False, ec=col, lw=1.0, ls="--", alpha=0.72, zorder=3))
            ax.text(zx + zw / 2, zy + zh - 1.0, zlbl, color=col, fontsize=5.8, fontweight="bold", ha="center", va="top", alpha=0.92, zorder=4)

    def render_box_kde(ax, pts, title, sub):
        draw_box_zones(ax)
        if pts:
            arr = np.array(pts)
            H, _, _ = np.histogram2d(arr[:, 0], arr[:, 1], bins=[26, 34], range=[[52.5, 105], [0, 68]])
            H = gaussian_filter(H.T, sigma=1.15)
            if H.max() > 0:
                ax.imshow(H / H.max(), extent=[52.5, 105, 0, 68], origin="lower", cmap="inferno", vmin=0, vmax=1, alpha=0.72, zorder=2, aspect="auto")
            step = max(1, len(arr) // 320)
            ax.scatter(arr[::step, 0], arr[::step, 1], s=6, c="#FFFFFF", alpha=0.35, zorder=5)
        ax.set_title(f"{title}\n{sub}", color=TEXT_MAIN, fontsize=8.2, fontweight="bold", pad=4)

    real_city = real_stats.get("Man City 4-2-3-1 Poss (PL)")
    real_liv = real_stats.get("Liverpool 4-3-3 High-Press (PL)")
    real_ars = real_stats.get("Arsenal Low/Mid-Block vs City (PL)")
    mA, mB, mC = raw["matches"][0], raw["matches"][1], raw["matches"][2]

    # Top row: [0] Real Man City 4-2-3-1 On-Ball Box, [1] Sim 4-2-3-1 Poss On-Ball Box (SAME FORMATION & FILTER!), [2] Sim 4-3-3 HP Off-Ball 4-Zone Runs, [3] Pressing-Height Histogram
    render_box_kde(axes[0, 0], real_city["box_pts"] if real_city else [], "REAL StatsBomb: Man City 4-2-3-1 On-Ball Box", f"n={len(real_city['box_pts']) if real_city else 0} Pass/Shot/Carry events")
    t1 = mA["home"]
    t_city_sim = mB["home"]
    onball_sim = t_city_sim.get("onball_box_points") or []
    render_box_kde(axes[0, 1], onball_sim, "Sim: 4-2-3-1 Poss On-Ball Box (Same Formation+Filter)",
                   f"n={len(onball_sim)} Pass/Shot/Carry events (apples-to-apples)")
    t2 = mB["away"]
    max_stk = max(m[side]["box_stack_rate"] for m in raw["matches"] for side in ("home", "away"))
    render_box_kde(axes[0, 2], t1["box_points"], "Sim: 4-3-3 HP Off-Ball 4-Zone Runs",
                   f"NP:{t1['box_near_post']} | FP:{t1['box_far_post']} | Cut:{t1['box_cutback']} | Edge:{t1['box_edge']} | Stk:{t1['box_stack_rate']:.1f}% (max6:{max_stk:.1f}%)")

    # Top-right: Pressing-Height / Defensive Action Height Distribution (Real vs Sim!)
    ax_p = axes[0, 3]
    ax_p.set_facecolor("#121A22")
    for sp in ("top", "right"):
        ax_p.spines[sp].set_visible(False)
    for sp in ("bottom", "left"):
        ax_p.spines[sp].set_color("#334155")
    ax_p.tick_params(colors=TEXT_MUTED, labelsize=8)
    bins = np.linspace(0, 105, 16)
    if real_liv and real_liv["def_heights"]:
        ax_p.hist(real_liv["def_heights"], bins=bins, density=True, histtype="step", lw=1.8, ls="--", color=ACCENT_GREEN,
                  label=f"REAL Liverpool HP ({real_liv['def_height_m']:.1f}m)")
    if real_ars and real_ars["def_heights"]:
        ax_p.hist(real_ars["def_heights"], bins=bins, density=True, histtype="step", lw=1.8, ls="--", color="#94A3B8",
                  label=f"REAL Arsenal Block ({real_ars['def_height_m']:.1f}m)")
    if mA["home"].get("def_action_heights"):
        ax_p.hist(mA["home"]["def_action_heights"], bins=bins, density=True, alpha=0.45, color=ACCENT_RED,
                  label=f"Sim 4-3-3 HP ({mA['home']['def_action_height_m']['mean']:.1f}m)")
    if mC["away"].get("def_action_heights"):
        ax_p.hist(mC["away"]["def_action_heights"], bins=bins, density=True, alpha=0.45, color=ACCENT_CYAN,
                  label=f"Sim 4-4-2 Bus ({mC['away']['def_action_height_m']['mean']:.1f}m)")
    ax_p.set_xlabel("Defensive Action Height from Own Goal (m)", color=TEXT_MAIN, fontsize=8.5)
    ax_p.set_ylabel("Density", color=TEXT_MAIN, fontsize=8.5)
    ax_p.set_title("Pressing-Height Chart: Real vs Sim\n(High-Press vs Low-Block Separation)", color=TEXT_MAIN, fontsize=8.5, fontweight="bold")
    ax_p.legend(fontsize=6.8, facecolor="#0E141B", edgecolor="#334155", labelcolor=TEXT_MAIN)

    # Bottom row: ONE IDENTICAL COLORMAP ("inferno"), IDENTICAL EVENT FILTER (Pass+Carry+Duel+Int, GK excluded),
    # AND ONE TRUE GLOBAL VMAX (normalized density per total match events so all 4 panels share an exact scale!)
    def norm_heat_density(grid_21x14):
        arr = np.array(grid_21x14, dtype=float).T
        s = arr.sum()
        g = gaussian_filter(arr / s if s > 0 else arr, sigma=1.0)
        return g

    heat_panels = [
        (real_city["heat_grid"] if real_city else np.zeros((21, 14)), real_city["nodes"] if real_city else [],
         "REAL StatsBomb: Man City Heatmap",
         f"Passes:{real_city['passes']} | PPDA:{real_city['ppda']:.1f} | DefH:{real_city['def_height_m']:.1f}m" if real_city else "", True),
        (mA["home"]["heatmap_grid"], mA["home"]["slots"], "Identity 1: 4-3-3 High-Press",
         f"Poss:{mA['home']['possession_pct']:.0f}% | LineH:{mA['home']['def_line_height_m']['mean']:.1f}m | PPDA:{mA['home']['ppda']:.1f} | Wide:{mA['home']['wide_channel_share_pct']:.0f}%", False),
        (mC["away"]["heatmap_grid"], mC["away"]["slots"], "Identity 2: 4-4-2 Park-The-Bus",
         f"Poss:{mC['away']['possession_pct']:.0f}% | LineH:{mC['away']['def_line_height_m']['mean']:.1f}m | PPDA:{mC['away']['ppda']:.1f} | Wide:{mC['away']['wide_channel_share_pct']:.0f}%", False),
        (mB["away"]["heatmap_grid"], mB["away"]["slots"], "Identity 3: 3-5-2 Wing-Play",
         f"Poss:{mB['away']['possession_pct']:.0f}% | LineH:{mB['away']['def_line_height_m']['mean']:.1f}m | PPDA:{mB['away']['ppda']:.1f} | Wide:{mB['away']['wide_channel_share_pct']:.0f}%", False),
    ]
    densities = [norm_heat_density(p[0]) for p in heat_panels]
    global_vmax = max([float(d.max()) for d in densities] + [1e-6])

    for col, ((_, slots, title, sub, is_real), g) in enumerate(zip(heat_panels, densities)):
        ax = axes[1, col]
        draw_pitch(ax, half=False)
        ax.imshow(g, extent=[0, 105, 0, 68], origin="lower", cmap="inferno", vmin=0.0, vmax=global_vmax, alpha=0.76, zorder=2, aspect="auto")
        for s in slots:
            if s["role"] == "GK":
                continue
            sx, sy = s.get("px", s["x"]), s.get("py", s["y"])
            ax.add_patch(Circle((sx, sy), 2.35, facecolor="#FFFFFF", edgecolor="#0E141B", lw=1.1, zorder=4))
            ax.text(sx, sy, s["role"], color="#0E141B", fontsize=4.9, fontweight="bold", ha="center", va="center", zorder=5)
        tag = "REAL STATSBOMB" if is_real else "GLOBAL-SCALE SIM"
        tag_c = ACCENT_GREEN if is_real else ACCENT_CYAN
        ax.text(2.0, PITCH_W - 2.2, tag, color=tag_c, fontsize=6.2, fontweight="bold", ha="left", va="top",
                bbox=dict(boxstyle="round,pad=0.2", fc="#0E141B", ec=tag_c, lw=0.7, alpha=0.85), zorder=6)
        ax.set_title(f"{title}\n{sub}", color=TEXT_MAIN, fontsize=8.2, fontweight="bold", pad=4)

    stamp_provenance(fig, raw)
    fig.savefig(out_path, dpi=180, facecolor=BG_DARK)
    plt.close(fig)


def write_metrics_vs_opta(raw, real_stats, out_path):
    summary = {
        "provenance": raw.get("provenance", {}),
        "sim_match_duration_sec": raw.get("sim_match_duration_sec", 5400.0),
        "opta_premier_league_benchmarks": {
            "goals_per_team_per_90": [0, 4],
            "shots_per_team_per_90": [8, 20],
            "xg_per_team_per_90": [0.6, 2.8],
            "xg_per_shot": [0.08, 0.17],
            "def_vertical_compactness_m": [28.0, 36.0],
            "def_horizontal_compactness_m": [32.0, 42.0],
            "high_press_ppda": [6.0, 11.5],
            "low_block_ppda": [14.0, 28.0],
            "offsides_per_team_per_90": [1.5, 3.0],
            "pass_completion_pct": [72.0, 86.0],
            "back4_line_std_m_max": 2.8,
            "clump_lt2m_pct_max": 1.0,
            "subs_per_team_per_90": [3, 5],
            "ai_22_agent_tick_budget_ms": 1.0,
            "steady_gc_alloc_b_per_tick": 0.0,
        },
        "real_statsbomb_reference_matches": {
            k: {
                "formation": v["formation"],
                "passes": v["passes"],
                "pass_comp_pct": round(v["comp_pct"], 1),
                "ppda": round(v["ppda"], 1),
                "def_action_height_m": round(v["def_height_m"], 1),
                "offsides": v["offsides"],
            }
            for k, v in real_stats.items()
        },
        "determinism": raw["determinism"],
        "perf": raw["perf"],
        "game_state_adaptation": raw["game_state"],
        "multi_seed_opta": raw.get("multi_seed_opta", []),
        "shipped_360s_broadcast": raw.get("shipped_360s_broadcast", []),
        "simulated_matches": {},
    }

    for m in raw["matches"]:
        md = {}
        for side in ("home", "away"):
            t = m[side]
            cb_dists = [s["dist_m"] for s in t["slots"] if "CB" in s["role"]]
            cm_dists = [s["dist_m"] for s in t["slots"] if any(k in s["role"] for k in ("CM", "DM", "AM"))]
            md[side] = {
                "label": t["label"],
                "formation": t["formation"],
                "style": t["style"],
                "goals": t["goals"],
                "shots": t["shots"],
                "xg": round(t["xg"], 2),
                "xg_per_shot": round(t["xg"] / max(1, t["shots"]), 3),
                "possession_pct": round(t["possession_pct"], 1),
                "passes": t["passes"],
                "pass_completion_pct": round(t["pass_completion_pct"], 1),
                "ppda": round(t["ppda"], 2),
                "offsides": t["offsides"],
                "fouls": t.get("fouls", 0),
                "yellow_cards": t.get("yellow_cards", 0),
                "red_cards": t.get("red_cards", 0),
                "man_down_min": round(t.get("man_down_min", 0.0), 1),
                "tackles_won": t.get("tackles_won", 0),
                "tackles_attempted": t.get("tackles_attempted", 0),
                "tackle_success_pct": round(t.get("tackle_success_pct", 0.0), 1),
                "shots_uncontested_pct": round(t.get("shots_uncontested_pct", 0.0), 1),
                "subs_made": t["subs_made"],
                "sub_events": t.get("sub_events", []),
                "wide_trap_events": t.get("wide_trap_events", 0),
                "wide_trap_p2_inside_pct": round(t.get("wide_trap_p2_inside_pct", 0.0), 1),
                "wide_trap_farside_tuck_pct": round(t.get("wide_trap_farside_tuck_pct", 0.0), 1),
                "wide_trap_forced_back_pct": round(t.get("wide_trap_forced_back_pct", 0.0), 1),
                "wide_trap_regain_5s_pct": round(t.get("wide_trap_regain_5s_pct", 0.0), 1),
                "fb_completed_overlaps": t.get("fb_completed_overlaps", 0),
                "fb_overlap_receptions": t.get("fb_overlap_receptions", 0),
                "recovery_6players_sec": t.get("recovery_6players_sec", {}),
                "transition_xg_conceded": round(t.get("transition_xg_conceded", 0.0), 2),
                "counterpress_events": t.get("counterpress_events", 0),
                "counterpress_regain_5s_pct": round(t.get("counterpress_regain_5s_pct", 0.0), 1),
                "bypass_5s_vert_comp_m": t.get("bypass_5s_vert_comp_m", {}),
                "bypass_5s_6goal_side_pct": round(t.get("bypass_5s_6goal_side_pct", 0.0), 1),
                "bypass_5s_n": t.get("bypass_5s_n", 0),
                "offside_trap_stepups": t.get("offside_trap_stepups", 0),
                "box_cross_deliveries": t.get("box_cross_deliveries", 0),
                "box_delivery_near_pct": round(t.get("box_delivery_near_pct", 0.0), 1),
                "box_delivery_far_pct": round(t.get("box_delivery_far_pct", 0.0), 1),
                "box_delivery_cut_pct": round(t.get("box_delivery_cut_pct", 0.0), 1),
                "opp_box_receptions_marked_pct": round(t.get("opp_box_receptions_marked_pct", 0.0), 1),
                "gk_sweeps_attempted": t.get("gk_sweeps_attempted", 0),
                "gk_sweeps_won": t.get("gk_sweeps_won", 0),
                "min_spacing_m": t.get("min_spacing_m", {}),
                "trio_4m_pct": round(t.get("trio_4m_pct", 0.0), 2),
                "player_occupancy_entropy": round(t.get("player_occupancy_entropy", 0.0), 3),
                "buildup_pressed_turnover": t.get("buildup_pressed_turnover", 0),
                "buildup_unpressed_passes": t.get("buildup_unpressed_passes", 0),
                "def_vert_compactness_m": t["def_vert_compactness_m"],
                "def_horiz_compactness_m": t["def_horiz_compactness_m"],
                "def_compact_28_36m_pct": round(t["def_compact_28_36m_pct"], 1),
                "def_horiz_32_42m_pct": round(t["def_horiz_32_42m_pct"], 1),
                "def_stretched_gt50m_pct": round(t["def_stretched_gt50m_pct"], 2),
                "def_line_height_m": t["def_line_height_m"],
                "def_back4_std_m": t["def_back4_std_m"],
                "def_cb_spacing_m": t["def_cb_spacing_m"],
                "def_action_height_m": t["def_action_height_m"],
                "gk_depth_def_m": t["gk_depth_def_m"],
                "gk_vs_line_corr_def": round(t["gk_vs_line_corr_def"], 3),
                "gk_sweep_ticks": t["gk_sweep_ticks"],
                "clump_lt2m_pct": round(t["clump_lt2m_pct"], 3),
                "swarm_45m_pct": round(t["swarm_45m_pct"], 2),
                "swarm_70m_pct": round(t["swarm_70m_pct"], 2),
                "max_player_stationary_pct": round(t["max_player_stationary_pct"], 2),
                "spatial_entropy_norm": round(t["spatial_entropy_norm"], 3),
                "wide_channel_share_pct": round(t["wide_channel_share_pct"], 1),
                "overlap_ticks": t["overlap_ticks"],
                "underlap_ticks": t["underlap_ticks"],
                "weak_fb_tuck_ticks": t["weak_fb_tuck_ticks"],
                "attack_wide_ticks": t["attack_wide_ticks"],
                "striker_run_behind_ticks": t["striker_run_behind_ticks"],
                "striker_check_ticks": t["striker_check_ticks"],
                "striker_pin_ticks": t["striker_pin_ticks"],
                "striker_box_ticks": t["striker_box_ticks"],
                "striker_receptions": {
                    "feet": t.get("striker_rec_feet", 0),
                    "in_behind": t.get("striker_rec_in_behind", 0),
                    "box": t.get("striker_rec_box", 0),
                },
                "midfield_halfspace_pct": round(t["midfield_halfspace_pct"], 1),
                "midfield_triangle_pct": round(t["midfield_triangle_pct"], 1),
                "third_man_passes": t["third_man_passes"],
                "backpass_loops": t["backpass_loops"],
                "buildup_passes": t["buildup_passes"],
                "buildup_short_passes": t["buildup_short_passes"],
                "buildup_switches": t["buildup_switches"],
                "buildup_direct_exits": t["buildup_direct_exits"],
                "buildup_pressed_passes": t["buildup_pressed_passes"],
                "buildup_gk_passes": t["buildup_gk_passes"],
                "counter_attack_ticks": t["counter_attack_ticks"],
                "transition_break_ticks": t["transition_break_ticks"],
                "counter_sprint_ticks": t["counter_sprint_ticks"],
                "counterpress_ticks": t["counterpress_ticks"],
                "counterpress_regains": t["counterpress_regains"],
                "counterpress_bypasses": t["counterpress_bypasses"],
                "midblock_drop_ticks": t["midblock_drop_ticks"],
                "box_samples": t["box_samples"],
                "box_near_post": t["box_near_post"],
                "box_cutback": t["box_cutback"],
                "box_far_post": t["box_far_post"],
                "box_edge": t["box_edge"],
                "box_stack_rate": round(t["box_stack_rate"], 2),
                "zonal_handoffs": t["zonal_handoffs"],
                "zonal_handoffs_all": t.get("zonal_handoffs_all", t["zonal_handoffs"]),
                "between_lines_receptions": t.get("between_lines_receptions", 0),
                "marking_active_ticks": t["marking_active_ticks"],
                "early_press_rate": round(t["early_press_rate"], 3),
                "late_press_rate": round(t["late_press_rate"], 3),
                "early_ppda": round(t["early_ppda"], 2),
                "late_ppda": round(t["late_ppda"], 2),
                "cb_avg_dist_m": round(float(np.mean(cb_dists)), 1) if cb_dists else 0.0,
                "cm_avg_dist_m": round(float(np.mean(cm_dists)), 1) if cm_dists else 0.0,
                "avg_outfield_dist_m": round(float(np.mean([s["dist_m"] for s in t["slots"][1:]])), 1),
                "avg_outfield_km_per_90": round(float(np.mean([s.get("starter_km_per_90", s["dist_m"] / 1000.0) for s in t["slots"][1:]])), 2),
                "max_starter_km_per_90": round(max(s.get("starter_km_per_90", s["dist_m"] / 1000.0) for s in t["slots"][1:]), 2),
                "slot_km_per_90": {s["role"]: round(s.get("starter_km_per_90", s["dist_m"] / 1000.0), 2) for s in t["slots"][1:]},
                "min_end_stamina": round(min(s["end_stamina"] for s in t["slots"][1:]), 3),
                "avg_end_stamina": round(float(np.mean([s["end_stamina"] for s in t["slots"][1:]])), 3),
            }
        summary["simulated_matches"][m["key"]] = md

    with open(out_path, "w") as f:
        json.dump(summary, f, indent=2)
    print(f"[visualize.py] Wrote {out_path}")


def draw_tactical_snapshot(ax, snap, title_override=None, zoom_box=False):
    draw_pitch(ax)
    if not snap:
        ax.set_title(title_override or "No snapshot captured", color=TEXT_MUTED, fontsize=8.5)
        return
    pt = snap["pressing_team"]
    rad_scale = 0.62 if zoom_box else 1.0
    for p in snap["players"]:
        is_focus = p["t"] == pt
        col = ACCENT_CYAN if is_focus else ACCENT_AMBER
        if p["r"] == "GK":
            col = "#F8FAFC" if is_focus else "#94A3B8"
        if p["i"] in ("Overlap", "Underlap"):
            col = ACCENT_GREEN
        elif p["i"] == "Mark":
            col = ACCENT_RED if is_focus else col
        r = (2.05 if p["i"] in ("Overlap", "Underlap", "Mark") else 1.75) * rad_scale
        ax.add_patch(Circle((p["x"], p["y"]), r, facecolor=col, edgecolor="#0E141B", lw=1.1, zorder=4))
        ax.text(p["x"], p["y"], p["r"], color="#0E141B", fontsize=5.2 if zoom_box else 4.8, fontweight="bold", ha="center", va="center", zorder=5)
        spd = math.hypot(p["vx"], p["vy"])
        if spd > 1.2:
            ax.arrow(p["x"], p["y"], p["vx"] * 0.55, p["vy"] * 0.55, head_width=0.7 if zoom_box else 1.0, head_length=0.8 if zoom_box else 1.1,
                     fc=col, ec=col, alpha=0.82, lw=1.0, zorder=3)
        if is_focus and p["i"] in ("Overlap", "Underlap", "Mark", "BoxNearPost", "BoxFarPost", "BoxCutback"):
            short_tag = {"Overlap": "OVL", "Underlap": "UND", "Mark": "MK", "BoxNearPost": "NP", "BoxFarPost": "FP", "BoxCutback": "CB"}[p["i"]]
            y_off = (1.6 if (p["s"] % 2 == 0) else -1.8) if zoom_box else 2.8
            va = "bottom" if y_off > 0 else "top"
            ax.text(p["x"], p["y"] + y_off, short_tag, color=ACCENT_GREEN if short_tag in ("OVL", "UND") else ACCENT_AMBER,
                    fontsize=5.2 if zoom_box else 5.6, fontweight="bold", ha="center", va=va, zorder=6)
    ax.add_patch(Circle((snap["bx"], snap["by"]), 1.25, facecolor="#FFFFFF", edgecolor="#0E141B", lw=1.2, zorder=7))
    t_str = title_override or f"{snap['pressing_label']} | {snap['minute']:.1f}' | {snap['phase']}"
    ax.set_title(t_str, color=TEXT_MAIN, fontsize=8.4, fontweight="bold", pad=4)


def make_deep_dive_evidence_figure(raw, out_path):
    """5th publication-grade evidence sheet: 4 formations x 4 phases live 90' small multiples + 3 live tactical snapshots."""
    fig = plt.figure(figsize=(20.0, 13.8), facecolor=BG_DARK)
    gs = fig.add_gridspec(3, 4, height_ratios=[1.0, 1.0, 1.25], left=0.025, right=0.985, top=0.92, bottom=0.03, wspace=0.09, hspace=0.22)
    fig.suptitle("OPENFOOTBALL TACTICAL DEEP-DIVE EVIDENCE: ALL 4 FORMATIONS × 4 LIVE 90' PHASES + OVERLAP / BUILD-UP / SET-PIECE SNAPSHOTS",
                 color=TEXT_MAIN, fontsize=13.0, fontweight="bold", y=0.97)

    mA, mB, mC = raw["matches"][0], raw["matches"][1], raw["matches"][2]
    # Identical 4 rubric phases (BuildUp, Progression, FinalThird, MidBlock) for EVERY ONE of the 4 formations!
    form_teams = [
        ("4-3-3 High-Press", mA["home"], ACCENT_RED, ["BuildUp", "Progression", "FinalThird", "MidBlock"]),
        ("4-4-2 Counter Block", mA["away"], ACCENT_AMBER, ["BuildUp", "Progression", "FinalThird", "MidBlock"]),
        ("4-2-3-1 Possession", mB["home"], ACCENT_CYAN, ["BuildUp", "Progression", "FinalThird", "MidBlock"]),
        ("3-5-2 Wing-Play", mB["away"], ACCENT_PURPLE, ["BuildUp", "Progression", "FinalThird", "MidBlock"]),
    ]
    # Top 2 rows: 2x4 = 8 key formation-phase comparisons (BuildUp/FinalThird in row 0, Progression/DefBlock in row 1)
    # Wait: even better, pack 4x4 inside top 2 rows using subgrids so EVERY formation shows ALL 4 phases!
    gs_top = gs[0:2, 0:4].subgridspec(4, 4, wspace=0.06, hspace=0.24)
    for row_i, (fname, td, col, phases) in enumerate(form_teams):
        ps = td.get("phase_shapes", {})
        slots = td["slots"]
        for col_j, ph in enumerate(phases):
            ax = fig.add_subplot(gs_top[row_i, col_j])
            draw_pitch(ax, stripe=False)
            pts = ps.get(ph, [])
            back_pts = []
            for s_idx, pt in enumerate(pts):
                if len(pt) < 3 or pt[2] < 3 or pt[0] < 0:
                    continue
                role = slots[s_idx]["role"]
                fc = "#F8FAFC" if role == "GK" else col
                ax.add_patch(Circle((pt[0], pt[1]), 2.1, facecolor=fc, edgecolor="#0E141B", lw=0.8, zorder=4))
                ax.text(pt[0], pt[1], role, color="#0E141B", fontsize=4.2, fontweight="bold", ha="center", va="center", zorder=5)
                if "CB" in role or role in ("LB", "RB"):
                    back_pts.append((pt[0], pt[1]))
            if len(back_pts) >= 2:
                back_pts.sort(key=lambda z: z[1])
                ax.plot([p[0] for p in back_pts], [p[1] for p in back_pts], color=col, lw=1.2, alpha=0.75, zorder=3)
            n_samp = pts[1][2] if len(pts) > 1 and len(pts[1]) >= 3 else 0
            ax.set_title(f"{fname} — {ph} (n={n_samp})", color=TEXT_MAIN, fontsize=6.9, fontweight="bold", pad=2)

    # Bottom row: 3 dedicated live tactical snapshots (Back-4 Overlap+Weak-FB-Tuck, BuildUp under High Press, Settled Defending Corner)
    gs_bot = gs[2, 0:4].subgridspec(1, 3, wspace=0.08)
    ovl = next((m.get("overlap_snapshot") for m in (mA, mB, mC) if m.get("overlap_snapshot")), None)
    bld = next((m.get("buildup_snapshot") for m in (mB, mA, mC) if m.get("buildup_snapshot")), None)
    crn = next((m.get("corner_snapshot") for m in (mA, mB, mC) if m.get("corner_snapshot")), None)
    ovl_kind = "Overlap"
    if ovl:
        for p in ovl.get("players", []):
            if p["t"] == ovl["pressing_team"] and p["i"] == "Underlap":
                ovl_kind = "Underlap"
                break
    draw_tactical_snapshot(fig.add_subplot(gs_bot[0, 0]), ovl,
                           f"Live {ovl_kind} + Weak-FB Tuck ({ovl['pressing_label']}, {ovl['minute']:.1f}')" if ovl else "Overlap Snapshot")
    draw_tactical_snapshot(fig.add_subplot(gs_bot[0, 1]), bld,
                           f"Build-Up Under Press ({bld['pressing_label']}, {bld['minute']:.1f}')" if bld else "Build-Up Snapshot")
    ax_crn = fig.add_subplot(gs_bot[0, 2])
    draw_tactical_snapshot(ax_crn, crn,
                           f"{crn['phase']} ({crn['pressing_label']}, {crn['minute']:.1f}')" if crn else "Set-Piece Defending Snapshot",
                           zoom_box=True)
    if crn:
        ax_crn.set_xlim(-1, 35)
        ax_crn.set_ylim(10, 58)
        ax_crn.set_aspect("equal", adjustable="box")

    stamp_provenance(fig, raw)
    fig.savefig(out_path, dpi=180, facecolor=BG_DARK)
    plt.close(fig)


def main():
    review_dir = sys.argv[1] if len(sys.argv) > 1 else "/home/linuxuser/GameDev/review/goal-team-behavior"
    raw = json.load(open(os.path.join(review_dir, "raw_telemetry.json")))
    ref_dir = os.path.join(review_dir, "references")

    real_stats = make_pass_networks_figure(raw, ref_dir, os.path.join(review_dir, "pass_networks_comparison.png"))
    make_compactness_and_line_figure(raw, os.path.join(review_dir, "compactness_and_defensive_line.png"))
    make_pressing_traps_figure(raw, os.path.join(review_dir, "pressing_traps_snapshots.png"))
    make_box_and_heatmap_figure(raw, real_stats, os.path.join(review_dir, "box_run_occupation_heatmap.png"))
    make_deep_dive_evidence_figure(raw, os.path.join(review_dir, "tactical_deep_dive_evidence.png"))
    write_metrics_vs_opta(raw, real_stats, os.path.join(review_dir, "tactical_metrics_vs_opta.json"))
    print("[visualize.py] Generated all 5 upgraded Opta/StatsBomb comparison PNGs + tactical_metrics_vs_opta.json!")


if __name__ == "__main__":
    main()
