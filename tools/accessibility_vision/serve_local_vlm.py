#!/usr/bin/env python3
"""FastAPI local multimodal server for AccessCity.

Two products share weights, not contracts:

- ``POST /v1/local-vlm/review`` — crop review for OSM overlays (human accept).
- ``POST /v1/assist/describe`` — traveller scene/OCR. Never writes overlays.

Default Development path: ``AiEnrichment__Provider=local-vlm`` against
``http://127.0.0.1:8096``. This is not UK F1 and not a detector — RampNet
still localises. Overlays write only after human accept.
"""
from __future__ import annotations

import argparse
import json
import os
import time
from contextlib import asynccontextmanager
from typing import Any, Optional

from local_vlm import (
    DEFAULT_PORT,
    FOR_ROUTE_DECISION,
    INCLUSIVE_MOBILITY_CITATION,
    PRIMARY_MLX_MODEL,
    VlmBackend,
    make_backend,
    resolve_model_id,
    review_crop,
    review_to_candidates,
)

from assist_describe import describe_scene

try:
    from fastapi import FastAPI, HTTPException
    from fastapi.middleware.cors import CORSMiddleware
    from fastapi.responses import JSONResponse
    from pydantic import BaseModel, ConfigDict, Field
except ImportError as exc:  # pragma: no cover
    raise SystemExit(
        "FastAPI is required to serve the local VLM. "
        "pip install -r tools/accessibility_vision/requirements-local-vlm.txt"
    ) from exc


class PhotoInput(BaseModel):
    model_config = ConfigDict(populate_by_name=True)
    url: Optional[str] = None
    image_base64: Optional[str] = Field(default=None, alias="imageBase64")
    path: Optional[str] = None
    crop_path: Optional[str] = Field(default=None, alias="cropPath")


class ReviewRequest(BaseModel):
    model_config = ConfigDict(populate_by_name=True)
    images: list[PhotoInput] = []
    photos: list[PhotoInput] = []
    osm_tags: Optional[dict[str, Any]] = Field(default=None, alias="osmTags")
    slope_percent: Optional[float] = Field(default=None, alias="slopePercent")
    observation: Optional[str] = None
    extra: Optional[str] = None


class DescribeRequest(BaseModel):
    model_config = ConfigDict(populate_by_name=True)
    images: list[PhotoInput] = []
    photos: list[PhotoInput] = []
    mode: str = "scene"
    heading: Optional[float] = None
    current_step: Optional[str] = Field(default=None, alias="currentStep")
    extra: Optional[str] = None


def _state_backend(app: FastAPI) -> VlmBackend:
    backend = getattr(app.state, "backend", None)
    if backend is None:
        raise HTTPException(status_code=503, detail="local VLM backend is not ready")
    return backend


def create_app(backend: Optional[VlmBackend] = None, model: Optional[str] = None) -> FastAPI:
    engine = backend or make_backend(os.environ.get("ACCESSCITY_LOCAL_VLM_BACKEND"), model_id=model)

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        app.state.backend = engine
        app.state.started = time.time()
        if engine.name == "mlx-vlm" and hasattr(engine, "load"):
            engine.load()
        yield

    app = FastAPI(
        title="AccessCity local VLM",
        version="1.0.0",
        lifespan=lifespan,
    )
    app.add_middleware(
        CORSMiddleware,
        allow_origins=["*"],
        allow_methods=["*"],
        allow_headers=["*"],
    )

    @app.get("/health")
    def health() -> dict[str, Any]:
        current = _state_backend(app)
        return {
            "ok": True,
            "backend": current.name,
            "model": current.model_id,
            "forRouteDecision": FOR_ROUTE_DECISION,
            "notDetector": True,
            "notUkF1": True,
            "inclusiveMobility": INCLUSIVE_MOBILITY_CITATION,
            "primaryModel": PRIMARY_MLX_MODEL,
            "unifiedMemoryHintGb": "36-64",
            "cropReview": "/v1/local-vlm/review",
            "assistDescribe": "/v1/assist/describe",
            "note": (
                "Crop review and traveller assist are separate contracts. "
                "RampNet remains the detector. This is not UK F1 and never "
                "auto-writes RouteSafetyCost."
            ),
        }

    @app.post("/v1/local-vlm/review")
    def review(request: ReviewRequest) -> JSONResponse:
        current = _state_backend(app)
        photos = list(request.images) + list(request.photos)
        result = review_crop(
            [photo.model_dump(by_alias=True) for photo in photos],
            osm=request.osm_tags,
            slope_percent=request.slope_percent,
            extra=request.observation or request.extra,
            backend=current,
        )
        return JSONResponse(result)

    @app.post("/v1/assist/describe")
    def assist_describe(request: DescribeRequest) -> JSONResponse:
        current = _state_backend(app)
        photos = list(request.images) + list(request.photos)
        result = describe_scene(
            [photo.model_dump(by_alias=True) for photo in photos],
            mode=request.mode,
            heading=request.heading,
            current_step=request.current_step,
            extra=request.extra,
            backend=current,
        )
        return JSONResponse(result)

    @app.post("/v1/assist/ocr")
    def assist_ocr(request: DescribeRequest) -> JSONResponse:
        current = _state_backend(app)
        photos = list(request.images) + list(request.photos)
        result = describe_scene(
            [photo.model_dump(by_alias=True) for photo in photos],
            mode="ocr",
            heading=request.heading,
            current_step=request.current_step,
            extra=request.extra,
            backend=current,
        )
        return JSONResponse(result)

    @app.post("/v1/chat/completions")
    def chat_completions(payload: dict[str, Any]) -> dict[str, Any]:
        current = _state_backend(app)
        messages = payload.get("messages") or []
        images: list[dict[str, Any]] = []
        texts: list[str] = []
        for message in messages:
            content = message.get("content")
            if isinstance(content, str):
                texts.append(content)
                continue
            if not isinstance(content, list):
                continue
            for part in content:
                if not isinstance(part, dict):
                    continue
                if part.get("type") == "text" and part.get("text"):
                    texts.append(str(part["text"]))
                image = part.get("image_url") or {}
                url = image.get("url") if isinstance(image, dict) else None
                if url:
                    images.append({"url": url})
                b64 = part.get("imageBase64") or part.get("image_base64")
                if b64:
                    images.append({"imageBase64": b64})
        result = review_crop(
            images,
            extra="\n".join(texts)[:2000],
            backend=current,
        )
        mapped = review_to_candidates(result)
        return {
            "id": "accesscity-local-vlm",
            "object": "chat.completion",
            "created": int(time.time()),
            "model": current.model_id,
            "choices": [
                {
                    "index": 0,
                    "message": {
                        "role": "assistant",
                        "content": json.dumps(mapped, ensure_ascii=False),
                    },
                    "finish_reason": "stop",
                }
            ],
            "accesscity": {
                "forRouteDecision": FOR_ROUTE_DECISION,
                "review": result,
            },
        }

    return app


def main(argv: Optional[list[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Serve AccessCity local VLM crop review")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=int(os.environ.get("ACCESSCITY_LOCAL_VLM_PORT") or DEFAULT_PORT))
    parser.add_argument("--backend", default=os.environ.get("ACCESSCITY_LOCAL_VLM_BACKEND") or "auto")
    parser.add_argument("--model", default=os.environ.get("ACCESSCITY_LOCAL_VLM_MODEL") or None)
    parser.add_argument("--download", action="store_true", help="Download weights then exit")
    args = parser.parse_args(argv)

    if args.download:
        from local_vlm import download_model

        path = download_model(args.model)
        print(json.dumps({"downloaded": str(path), "model": resolve_model_id(args.model)}, indent=2))
        return 0

    os.environ["ACCESSCITY_LOCAL_VLM_BACKEND"] = args.backend
    backend = make_backend(args.backend, model_id=args.model)
    app = create_app(backend=backend, model=args.model)
    try:
        import uvicorn
    except ImportError as exc:
        raise SystemExit("uvicorn is required. pip install -r tools/accessibility_vision/requirements-local-vlm.txt") from exc
    uvicorn.run(app, host=args.host, port=args.port)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
