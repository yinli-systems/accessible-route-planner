#!/usr/bin/env python3
"""Minimal Mapbox Vector Tile (MVT) codec for Mapillary z14 `image` layers.

Prefers ``mapbox_vector_tile`` when installed. Otherwise decodes the protobuf
spec (v2.1) with the stdlib only so London enumeration does not need a pip
install. Geometry is returned in tile-local pixels with y growing south
(slippy-map / ``y_coord_down``), matching Project Sidewalk auto-labeler.
"""
from __future__ import annotations

import gzip
import math
import struct
from typing import Any


def lonlat_to_tile(lon: float, lat: float, zoom: int) -> tuple[int, int]:
    lat = min(max(lat, -85.05112878), 85.05112878)
    n = 2.0 ** zoom
    x = int((lon + 180.0) / 360.0 * n)
    lat_rad = math.radians(lat)
    y = int((1.0 - math.log(math.tan(lat_rad) + 1.0 / math.cos(lat_rad)) / math.pi) / 2.0 * n)
    max_index = int(n) - 1
    return max(0, min(x, max_index)), max(0, min(y, max_index))


def tile_range(west: float, south: float, east: float, north: float, zoom: int) -> tuple[int, int, int, int]:
    x0, y_north = lonlat_to_tile(west, north, zoom)
    x1, y_south = lonlat_to_tile(east, south, zoom)
    return min(x0, x1), min(y_north, y_south), max(x0, x1), max(y_north, y_south)


def tile_point_to_lonlat(px: float, py: float, tile_x: int, tile_y: int, zoom: int, extent: int) -> tuple[float, float]:
    n = 2.0 ** zoom
    x = (tile_x + px / float(extent)) / n
    y = (tile_y + py / float(extent)) / n
    lon = x * 360.0 - 180.0
    lat = math.degrees(math.atan(math.sinh(math.pi * (1.0 - 2.0 * y))))
    return lon, lat


def maybe_decompress(tile_bytes: bytes) -> bytes:
    if len(tile_bytes) >= 2 and tile_bytes[0] == 0x1F and tile_bytes[1] == 0x8B:
        return gzip.decompress(tile_bytes)
    return tile_bytes


def decode_tile(tile_bytes: bytes) -> dict[str, Any]:
    raw = maybe_decompress(tile_bytes)
    try:
        import mapbox_vector_tile  # type: ignore
    except ImportError:
        return decode_tile_builtin(raw)
    try:
        layers = mapbox_vector_tile.decode(raw, default_options={"y_coord_down": True})
    except TypeError:
        layers = mapbox_vector_tile.decode(raw, y_coord_down=True)
    return _normalize_decoded_layers(layers)


def _normalize_decoded_layers(layers: dict[str, Any]) -> dict[str, Any]:
    normalized: dict[str, Any] = {}
    for name, layer in (layers or {}).items():
        if not isinstance(layer, dict):
            continue
        features = []
        for feature in layer.get("features") or []:
            geometry = feature.get("geometry") or {}
            coords = geometry.get("coordinates")
            point = _first_point(coords)
            features.append(
                {
                    "id": feature.get("id"),
                    "properties": dict(feature.get("properties") or {}),
                    "geometry": {"type": "Point", "coordinates": point} if point is not None else geometry,
                }
            )
        normalized[name] = {
            "extent": int(layer.get("extent") or 4096),
            "version": layer.get("version"),
            "features": features,
        }
    return normalized


def _first_point(coords: Any) -> tuple[float, float] | None:
    if coords is None:
        return None
    if isinstance(coords, (list, tuple)) and len(coords) >= 2 and not isinstance(coords[0], (list, tuple)):
        return float(coords[0]), float(coords[1])
    if isinstance(coords, (list, tuple)) and coords:
        return _first_point(coords[0])
    return None


def decode_tile_builtin(raw: bytes) -> dict[str, Any]:
    layers: dict[str, Any] = {}
    for field, _wire, value in _read_message(raw):
        if field != 3:
            continue
        layer = _parse_layer(value)
        layers[layer["name"]] = layer
    return layers


def _parse_layer(payload: bytes) -> dict[str, Any]:
    name = ""
    extent = 4096
    version = 1
    keys: list[str] = []
    values: list[Any] = []
    features: list[dict[str, Any]] = []
    for field, _wire, value in _read_message(payload):
        if field == 1:
            name = value.decode("utf-8") if isinstance(value, (bytes, bytearray)) else str(value)
        elif field == 2:
            features.append(_parse_feature(value))
        elif field == 3:
            keys.append(value.decode("utf-8") if isinstance(value, (bytes, bytearray)) else str(value))
        elif field == 4:
            values.append(_parse_value(value))
        elif field == 5:
            extent = int(value)
        elif field == 15:
            version = int(value)
    decoded_features = []
    for feature in features:
        props = {}
        tags = feature.get("tags") or []
        for index in range(0, len(tags) - 1, 2):
            key_i = tags[index]
            val_i = tags[index + 1]
            if 0 <= key_i < len(keys) and 0 <= val_i < len(values):
                props[keys[key_i]] = values[val_i]
        point = _decode_point_geometry(feature.get("geometry") or [])
        decoded_features.append(
            {
                "id": feature.get("id"),
                "properties": props,
                "geometry": {"type": "Point", "coordinates": point} if point is not None else {"type": "Unknown"},
            }
        )
    return {"name": name, "extent": extent, "version": version, "features": decoded_features}


def _parse_feature(payload: bytes) -> dict[str, Any]:
    feature_id = None
    tags: list[int] = []
    geom_type = 0
    geometry: list[int] = []
    for field, wire, value in _read_message(payload):
        if field == 1:
            feature_id = int(value)
        elif field == 2:
            tags.extend(_as_packed_varints(wire, value))
        elif field == 3:
            geom_type = int(value)
        elif field == 4:
            geometry.extend(_as_packed_varints(wire, value))
    return {"id": feature_id, "tags": tags, "type": geom_type, "geometry": geometry}


def _parse_value(payload: bytes) -> Any:
    parsed: Any = None
    for field, _wire, value in _read_message(payload):
        if field == 1:
            parsed = value.decode("utf-8") if isinstance(value, (bytes, bytearray)) else value
        elif field == 2:
            parsed = struct.unpack("<f", value)[0] if isinstance(value, (bytes, bytearray)) else float(value)
        elif field == 3:
            parsed = struct.unpack("<d", value)[0] if isinstance(value, (bytes, bytearray)) else float(value)
        elif field == 4:
            parsed = int(value)
        elif field == 5:
            parsed = int(value)
        elif field == 6:
            parsed = _zigzag(int(value))
        elif field == 7:
            parsed = bool(value)
    return parsed


def _decode_point_geometry(commands: list[int]) -> tuple[float, float] | None:
    i = 0
    x = 0
    y = 0
    first: tuple[float, float] | None = None
    while i < len(commands):
        cmd_int = commands[i]
        i += 1
        cmd = cmd_int & 0x7
        count = cmd_int >> 3
        if cmd in (1, 2):
            for _ in range(count):
                if i + 1 >= len(commands):
                    return first
                x += _zigzag(commands[i])
                y += _zigzag(commands[i + 1])
                i += 2
                if first is None:
                    first = (float(x), float(y))
        elif cmd == 7:
            continue
        else:
            break
    return first


def _zigzag(n: int) -> int:
    return (n >> 1) ^ -(n & 1)


def _zigzag_encode(n: int) -> int:
    return (n << 1) ^ (n >> 63)


def _as_packed_varints(wire: int, value: Any) -> list[int]:
    if wire == 0:
        return [int(value)]
    if isinstance(value, (bytes, bytearray)):
        return list(_iter_varints(bytes(value)))
    return [int(value)]


def _read_message(buf: bytes):
    i = 0
    n = len(buf)
    while i < n:
        key, i = _read_varint(buf, i)
        field = key >> 3
        wire = key & 7
        if wire == 0:
            value, i = _read_varint(buf, i)
            yield field, wire, value
        elif wire == 1:
            value = buf[i : i + 8]
            i += 8
            yield field, wire, value
        elif wire == 2:
            length, i = _read_varint(buf, i)
            value = buf[i : i + length]
            i += length
            yield field, wire, value
        elif wire == 5:
            value = buf[i : i + 4]
            i += 4
            yield field, wire, value
        else:
            break


def _read_varint(buf: bytes, i: int) -> tuple[int, int]:
    shift = 0
    result = 0
    while i < len(buf):
        byte = buf[i]
        i += 1
        result |= (byte & 0x7F) << shift
        if byte < 0x80:
            return result, i
        shift += 7
        if shift > 70:
            break
    return result, i


def _iter_varints(buf: bytes):
    i = 0
    while i < len(buf):
        value, i = _read_varint(buf, i)
        yield value


def _varint(n: int) -> bytes:
    out = bytearray()
    n = int(n)
    while n > 0x7F:
        out.append((n & 0x7F) | 0x80)
        n >>= 7
    out.append(n)
    return bytes(out)


def _key(field: int, wire: int) -> bytes:
    return _varint((field << 3) | wire)


def encode_point_layer(
    name: str,
    features: list[dict[str, Any]],
    extent: int = 4096,
    version: int = 2,
) -> bytes:
    """Encode a tiny MVT (one point layer) for tests. Not used on the live API."""
    keys: list[str] = []
    values: list[Any] = []
    key_index: dict[str, int] = {}
    value_index: dict[tuple[str, Any], int] = {}

    def intern_key(key: str) -> int:
        if key not in key_index:
            key_index[key] = len(keys)
            keys.append(key)
        return key_index[key]

    def intern_value(val: Any) -> int:
        marker = (type(val).__name__, val)
        if marker not in value_index:
            value_index[marker] = len(values)
            values.append(val)
        return value_index[marker]

    feature_blobs = []
    for feature in features:
        props = feature.get("properties") or {}
        tags = []
        for key, val in props.items():
            tags.append(intern_key(str(key)))
            tags.append(intern_value(val))
        px, py = feature["geometry"]["coordinates"]
        geom = [_varint((1 << 3) | 1), _varint(_zigzag_encode(int(px))), _varint(_zigzag_encode(int(py)))]
        blob = bytearray()
        if feature.get("id") is not None:
            blob += _key(1, 0) + _varint(int(feature["id"]))
        packed_tags = b"".join(_varint(tag) for tag in tags)
        blob += _key(2, 2) + _varint(len(packed_tags)) + packed_tags
        blob += _key(3, 0) + _varint(1)  # POINT
        packed_geom = b"".join(geom)
        blob += _key(4, 2) + _varint(len(packed_geom)) + packed_geom
        feature_blobs.append(bytes(blob))

    layer = bytearray()
    encoded_name = name.encode("utf-8")
    layer += _key(1, 2) + _varint(len(encoded_name)) + encoded_name
    for blob in feature_blobs:
        layer += _key(2, 2) + _varint(len(blob)) + blob
    for key in keys:
        encoded = key.encode("utf-8")
        layer += _key(3, 2) + _varint(len(encoded)) + encoded
    for val in values:
        encoded_val = _encode_value(val)
        layer += _key(4, 2) + _varint(len(encoded_val)) + encoded_val
    layer += _key(5, 0) + _varint(extent)
    layer += _key(15, 0) + _varint(version)
    return _key(3, 2) + _varint(len(layer)) + bytes(layer)


def _encode_value(val: Any) -> bytes:
    blob = bytearray()
    if isinstance(val, bool):
        blob += _key(7, 0) + _varint(1 if val else 0)
    elif isinstance(val, str):
        encoded = val.encode("utf-8")
        blob += _key(1, 2) + _varint(len(encoded)) + encoded
    elif isinstance(val, float):
        blob += _key(3, 1) + struct.pack("<d", float(val))
    elif isinstance(val, int):
        if val < 0:
            blob += _key(6, 0) + _varint(_zigzag_encode(val))
        else:
            blob += _key(5, 0) + _varint(val)
    else:
        encoded = str(val).encode("utf-8")
        blob += _key(1, 2) + _varint(len(encoded)) + encoded
    return bytes(blob)


def panos_from_tile(
    tile_bytes: bytes,
    tile_x: int,
    tile_y: int,
    zoom: int,
    west: float,
    south: float,
    east: float,
    north: float,
) -> dict[str, dict[str, Any]]:
    """Return ``{image_id: record}`` for ``is_pano`` points inside the bbox."""
    layers = decode_tile(tile_bytes)
    image_layer = layers.get("image") or {}
    extent = int(image_layer.get("extent") or 4096)
    panos: dict[str, dict[str, Any]] = {}
    for feature in image_layer.get("features") or []:
        props = feature.get("properties") or {}
        if not _is_true(props.get("is_pano")):
            continue
        coords = (feature.get("geometry") or {}).get("coordinates")
        if not coords or len(coords) < 2:
            continue
        px, py = float(coords[0]), float(coords[1])
        if 0.0 <= px <= extent and 0.0 <= py <= extent:
            lon, lat = tile_point_to_lonlat(px, py, tile_x, tile_y, zoom, extent)
        else:
            lon, lat = px, py
        if not (west <= lon <= east and south <= lat <= north):
            continue
        image_id = props.get("id", feature.get("id"))
        if image_id is None:
            continue
        panos[str(image_id)] = {
            "id": str(image_id),
            "lon": lon,
            "lat": lat,
            "captured_at": int(props.get("captured_at") or 0),
            "is_pano": True,
            "quality_score": float(props.get("quality_score") or 0.0),
            "tile": [zoom, tile_x, tile_y],
        }
    return panos


def _is_true(value: Any) -> bool:
    if value is True or value == 1:
        return True
    if isinstance(value, str) and value.strip().lower() in {"true", "1", "yes"}:
        return True
    return False
