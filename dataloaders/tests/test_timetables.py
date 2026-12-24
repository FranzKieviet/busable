import pytest

from transit_dataloader.gtfs_feed import GtfsFeed
from transit_dataloader.timetables import TimetableError, build_timetables, read_calendar

CALENDAR = """
service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date
WK,1,1,1,1,1,0,0,20260101,20261231
SUN,0,0,0,0,0,0,1,20260101,20261231
"""
STOPS = """
stop_id,stop_name,stop_lat,stop_lon
A,A,37.0,-122.0
B,B,37.1,-122.0
C,C,37.2,-122.0
D,D,37.3,-122.0
"""
ROUTES = """
route_id,route_short_name,route_long_name
R,R,Route R
"""


def feed_with(make_feed, trips, stop_times, calendar=CALENDAR, name="feed"):
    tables = {"agency": "agency_id,agency_name\n1,T", "stops": STOPS, "routes": ROUTES, "trips": trips, "stop_times": stop_times}
    if calendar is not None:
        tables["calendar"] = calendar
    return GtfsFeed.from_directory(make_feed(tables, name))


def build(make_feed, trips, stop_times, **kwargs):
    with feed_with(make_feed, trips, stop_times, **kwargs) as feed:
        warnings = []
        patterns, built = build_timetables("t", feed, warnings, today=20260601)
        return patterns, {t["trip_id"]: t for t in built}, warnings


def test_times_past_midnight_do_not_wrap(make_feed):
    patterns, trips, _ = build(
        make_feed,
        "trip_id,route_id,service_id,trip_headsign,direction_id\nlate,R,WK,Owl,0",
        # Rows out of order and the middle stop untimed: sorted by stop_sequence, then interpolated
        "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n"
        "late,25:20:00,25:20:00,C,3\n"
        "late,23:50:00,23:51:00,A,1\n"
        "late,,,B,2\n",
    )
    trip = trips["t_trip_late"]
    # 23:50 / 23:51 at A; B halfway between A's departure and C's arrival (24:35:30); 25:20 at C (91200, not 4800)
    assert trip["arrivals"] == [85800, 88530, 91200]
    assert trip["departures"] == [85860, 88530, 91200]
    assert [s["stop_id"] for s in patterns[0]["stops"]] == ["t_stop_A", "t_stop_B", "t_stop_C"]
    assert trip["runs_on"] == [1, 2, 3, 4, 5]
    assert (trip["start_date"], trip["end_date"]) == (20260101, 20261231)
    assert trip["headsign"] == "Owl"


def test_different_stop_lists_on_one_route_are_different_patterns(make_feed):
    patterns, trips, _ = build(
        make_feed,
        "trip_id,route_id,service_id,direction_id\nfull,R,WK,0\nshort,R,WK,0\nfull2,R,SUN,0",
        "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n"
        "full,08:00:00,08:00:00,A,1\nfull,08:05:00,08:05:00,B,2\nfull,08:10:00,08:10:00,C,3\n"
        "short,09:00:00,09:00:00,A,1\nshort,09:05:00,09:05:00,B,2\n"
        "full2,10:00:00,10:00:00,A,1\nfull2,10:05:00,10:05:00,B,2\nfull2,10:10:00,10:10:00,C,3\n",
    )
    assert len(patterns) == 2
    assert trips["t_trip_full"]["pattern_id"] == trips["t_trip_full2"]["pattern_id"]
    assert trips["t_trip_full"]["pattern_id"] != trips["t_trip_short"]["pattern_id"]
    assert trips["t_trip_full2"]["runs_on"] == [7]
    # Both patterns belong to the same routes document (route and direction)
    assert {p["route_id"] for p in patterns} == {"t_route_R_0"}


def test_same_stops_with_different_boarding_rules_are_different_patterns(make_feed):
    patterns, trips, _ = build(
        make_feed,
        "trip_id,route_id,service_id,direction_id\nnormal,R,WK,0\nexpress,R,WK,0\nblank,R,WK,0",
        "trip_id,arrival_time,departure_time,stop_id,stop_sequence,pickup_type,drop_off_type\n"
        "normal,08:00:00,08:00:00,A,1,0,0\nnormal,08:10:00,08:10:00,B,2,0,0\n"
        "express,09:00:00,09:00:00,A,1,0,1\nexpress,09:10:00,09:10:00,B,2,1,0\n"
        "blank,10:00:00,10:00:00,A,1,,\nblank,10:10:00,10:10:00,B,2,,\n",
    )
    assert len(patterns) == 2
    # Blank means allowed, so it shares the pattern of the trip with explicit 0s
    assert trips["t_trip_blank"]["pattern_id"] == trips["t_trip_normal"]["pattern_id"]
    express = next(p for p in patterns if p["pattern_id"] == trips["t_trip_express"]["pattern_id"])
    assert express["stops"] == [
        {"stop_id": "t_stop_A", "can_board": True, "can_exit": False},
        {"stop_id": "t_stop_B", "can_board": False, "can_exit": True},
    ]


def test_directions_are_different_patterns_even_with_the_same_stops(make_feed):
    patterns, trips, _ = build(
        make_feed,
        "trip_id,route_id,service_id,direction_id\nout,R,WK,0\nback,R,WK,1",
        "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n"
        "out,08:00:00,08:00:00,A,1\nout,08:10:00,08:10:00,B,2\n"
        "back,09:00:00,09:00:00,A,1\nback,09:10:00,09:10:00,B,2\n",
    )
    assert {p["route_id"] for p in patterns} == {"t_route_R_0", "t_route_R_1"}
    assert trips["t_trip_out"]["pattern_id"] != trips["t_trip_back"]["pattern_id"]


def test_pattern_ids_are_stable_between_loads(make_feed):
    args = ("trip_id,route_id,service_id,direction_id\nx,R,WK,0",
            "trip_id,arrival_time,departure_time,stop_id,stop_sequence\nx,08:00:00,08:00:00,A,1\nx,08:10:00,08:10:00,B,2\n")
    first, _, _ = build(make_feed, *args, name="one")
    second, _, _ = build(make_feed, *args, name="two")
    assert first[0]["pattern_id"] == second[0]["pattern_id"]


def test_missing_calendar_fails(make_feed):
    with pytest.raises(TimetableError, match="calendar.txt is missing"):
        build(make_feed, "trip_id,route_id,service_id,direction_id\nx,R,WK,0",
              "trip_id,arrival_time,departure_time,stop_id,stop_sequence\nx,08:00:00,08:00:00,A,1\n", calendar=None)


def test_empty_calendar_fails(make_feed):
    with pytest.raises(TimetableError, match="no services"):
        with feed_with(make_feed, "trip_id,route_id,service_id,direction_id\nx,R,WK,0", "trip_id\n",
                       calendar="service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date") as feed:
            read_calendar(feed)


def test_unknown_service_id_fails(make_feed):
    with pytest.raises(TimetableError, match="NOPE"):
        build(make_feed, "trip_id,route_id,service_id,direction_id\nx,R,NOPE,0",
              "trip_id,arrival_time,departure_time,stop_id,stop_sequence\nx,08:00:00,08:00:00,A,1\n")


def test_expired_feed_warns(make_feed):
    with feed_with(make_feed, "trip_id,route_id,service_id,direction_id\nx,R,WK,0",
                   "trip_id,arrival_time,departure_time,stop_id,stop_sequence\nx,08:00:00,08:00:00,A,1\nx,08:10:00,08:10:00,B,2\n") as feed:
        warnings = []
        build_timetables("t", feed, warnings, today=20270115)
    assert warnings == ["Feed has expired: calendar.txt service ended 20261231"]
