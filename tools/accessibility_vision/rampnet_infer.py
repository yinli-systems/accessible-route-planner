#!/usr/bin/env python3
"""RampNet heatmap inference for London Mapillary panos (local cached weights).

Paper operating point is 0.55. Deployment / proposal mining default is 0.30.
One forward pass reports both. Does not write RouteSafetyCost.
"""
from __future__ import annotations

from pathlib import Path
from typing import Any

import numpy as np

from evaluate_rampnet_detection import detections_from_heatmap, local_peaks, preprocess_image


PAPER_THRESHOLD = 0.55
DEPLOYMENT_THRESHOLD = 0.30
INPUT_HEIGHT = 2048
INPUT_WIDTH = 4096
MIN_PEAK_DISTANCE = 10
MAX_PEAKS = 64
DEFAULT_MODEL_DIR = Path(__file__).resolve().parent / "models" / "rampnet-model"


def model_is_cached(model_dir: Path | None = None) -> bool:
    path = Path(model_dir or DEFAULT_MODEL_DIR)
    return (path / "model.safetensors").is_file() or (path / "pytorch_model.bin").is_file()


def load_rampnet(model_dir: Path | None = None, device: str = "auto"):
    import torch
    from transformers import AutoModel

    path = Path(model_dir or DEFAULT_MODEL_DIR)
    if device == "auto":
        if torch.cuda.is_available():
            device = "cuda"
        elif getattr(torch.backends, "mps", None) and torch.backends.mps.is_available():
            device = "mps"
        else:
            device = "cpu"
    model = AutoModel.from_pretrained(str(path), trust_remote_code=True)
    model.to(device)
    model.eval()
    return model, device


def infer_pano(model, device: str, image, peak_threshold: float = DEPLOYMENT_THRESHOLD) -> dict[str, Any]:
    import torch

    tensor = preprocess_image(image, INPUT_HEIGHT, INPUT_WIDTH).unsqueeze(0).to(device)
    with torch.no_grad():
        heatmap = model(tensor)
        if hasattr(heatmap, "cpu"):
            heatmap = heatmap.squeeze().cpu().numpy()
        else:
            heatmap = np.asarray(heatmap).squeeze()
    heatmap = np.clip(heatmap.astype(np.float32), 0.0, 1.0)
    width, height = INPUT_WIDTH, INPUT_HEIGHT
    dets_deploy = detections_from_heatmap(
        heatmap, 0, width, height, DEPLOYMENT_THRESHOLD, MIN_PEAK_DISTANCE, MAX_PEAKS
    )
    dets_paper = [det for det in dets_deploy if det.score >= PAPER_THRESHOLD]
    return {
        "heatmapShape": list(heatmap.shape),
        "thresholdPaper": PAPER_THRESHOLD,
        "thresholdDeployment": DEPLOYMENT_THRESHOLD,
        "detections": [
            {
                "x_normalized": det.x / width,
                "y_normalized": det.y / height,
                "confidence": det.score,
            }
            for det in dets_deploy
            if det.score >= peak_threshold
        ],
        "detectionsAt030": [
            {
                "x_normalized": det.x / width,
                "y_normalized": det.y / height,
                "confidence": det.score,
            }
            for det in dets_deploy
        ],
        "detectionsAt055": [
            {
                "x_normalized": det.x / width,
                "y_normalized": det.y / height,
                "confidence": det.score,
            }
            for det in dets_paper
        ],
        "n030": len(dets_deploy),
        "n055": len(dets_paper),
        "maxScore": float(heatmap.max()) if heatmap.size else 0.0,
    }
