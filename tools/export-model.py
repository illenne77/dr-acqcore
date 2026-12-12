# Exports the public chest X-ray classifier to ONNX and records PyTorch reference scores.
#
# Model:   TorchXRayVision DenseNet121, weights "densenet121-res224-nih" (trained on NIH ChestX-ray14).
# Output:  testdata/downloaded/chest-nih.onnx   (git-ignored, never committed)
#          tools/ai-reference.json              (committed: labels, checksums, PyTorch scores)
# Needs:   torch, torchxrayvision, onnx, onnxruntime, onnxscript, pydicom, opencv-python-headless
#          and testdata/downloaded/chest.dcm (run tools/Get-TestData.ps1 first).
#
#   python tools/export-model.py
#
# See docs/decisions/ADR-0002-ai-model-weights.md for sources and licence notes.
import hashlib
import json
import pathlib
import sys

import cv2
import numpy as np
import onnx
import onnxruntime
import pydicom
import torch
import torchxrayvision as xrv

WEIGHTS = "densenet121-res224-nih"
SIZE = 224
REPO = pathlib.Path(__file__).resolve().parent.parent
DOWNLOADS = REPO / "testdata" / "downloaded"
ONNX_PATH = DOWNLOADS / "chest-nih.onnx"
REFERENCE_PATH = REPO / "tools" / "ai-reference.json"
IMAGE_PATH = DOWNLOADS / "chest.dcm"


class ExportModel(torch.nn.Module):
    """Same maths as xrv DenseNet.forward (sigmoid, then op_norm), written without boolean-mask
    assignment so that it exports to ONNX. Outputs without a trained label stay at 0.5."""

    def __init__(self, model):
        super().__init__()
        self.model = model
        thresholds = model.op_threshs.detach().clone().float()
        valid = ~torch.isnan(thresholds)
        self.register_buffer("valid", valid)
        self.register_buffer("thresholds", torch.where(valid, thresholds, torch.full_like(thresholds, 0.5)))

    def forward(self, x):
        features = self.model.features2(x)
        p = torch.sigmoid(self.model.classifier(features))
        t = self.thresholds
        low = p / (t * 2)
        high = 1.0 - (1.0 - p) / ((1.0 - t) * 2)
        y = torch.where(p < t, low, high)
        return torch.where(self.valid, y, torch.full_like(y, 0.5))


def sha256(path):
    return hashlib.sha256(pathlib.Path(path).read_bytes()).hexdigest()


def reference_input():
    """The reference image as the model input: bright bone, [-1024, 1024], centre crop, 224x224.
    Uses TorchXRayVision's own transforms with the OpenCV (INTER_AREA) resizer, which is what
    the C++ engine's acq::aiPreprocess does too."""
    ds = pydicom.dcmread(IMAGE_PATH)
    pixels = ds.pixel_array.astype(np.float32)
    max_value = float((1 << int(ds.BitsStored)) - 1)
    if ds.PhotometricInterpretation == "MONOCHROME1":
        pixels = max_value - pixels  # make bone bright, the polarity the model was trained on
    img = xrv.datasets.normalize(pixels, max_value)[None, ...]
    img = xrv.datasets.XRayCenterCrop()(img)
    img = xrv.datasets.XRayResizer(SIZE, engine="cv2")(img)
    return img[None, ...].astype(np.float32)  # 1 x 1 x 224 x 224


def main():
    if not IMAGE_PATH.exists():
        sys.exit(f"missing {IMAGE_PATH}: run tools/Get-TestData.ps1 first")
    DOWNLOADS.mkdir(parents=True, exist_ok=True)
    torch.manual_seed(0)

    model = xrv.models.DenseNet(weights=WEIGHTS, cache_dir=str(DOWNLOADS / "xrv-cache"))
    model.eval()
    export = ExportModel(model).eval()
    labels = list(model.pathologies)

    x = torch.from_numpy(reference_input())
    with torch.no_grad():
        original = model(x)[0].numpy()        # the library's own forward
        rewritten = export(x)[0].numpy()      # the export-friendly rewrite
    trained = [i for i, name in enumerate(labels) if name]
    rewrite_diff = float(np.max(np.abs(original[trained] - rewritten[trained])))
    if rewrite_diff > 1e-6:
        sys.exit(f"export rewrite differs from the library forward by {rewrite_diff}")

    torch.onnx.export(export, (x,), str(ONNX_PATH), input_names=["image"], output_names=["scores"],
                      opset_version=17, dynamo=False)
    proto = onnx.load(str(ONNX_PATH))
    for key, value in {
        "acqcore.model": f"TorchXRayVision DenseNet121 ({WEIGHTS})",
        "acqcore.library": f"torchxrayvision {xrv.__version__}",
        "acqcore.labels": json.dumps(labels),
    }.items():
        entry = proto.metadata_props.add()
        entry.key, entry.value = key, value
    onnx.checker.check_model(proto)
    onnx.save(proto, str(ONNX_PATH))

    session = onnxruntime.InferenceSession(str(ONNX_PATH), providers=["CPUExecutionProvider"])
    onnx_scores = session.run(None, {"image": x.numpy()})[0][0]
    onnx_diff = float(np.max(np.abs(onnx_scores[trained] - original[trained])))

    weights_file = next((DOWNLOADS / "xrv-cache").glob("nih-densenet121*.pt"))
    if REFERENCE_PATH.exists():
        # The committed reference pins the weights file. A different file means different scores.
        pinned = json.loads(REFERENCE_PATH.read_text(encoding="utf-8")).get("weightsSha256")
        if pinned and pinned != sha256(weights_file):
            sys.exit(f"{weights_file.name}: sha256 differs from the one pinned in {REFERENCE_PATH.name}")
    reference = {
        "model": f"TorchXRayVision DenseNet121 ({WEIGHTS})",
        "weightsFile": weights_file.name,
        "weightsSha256": sha256(weights_file),
        "onnxFile": ONNX_PATH.name,
        "input": {"name": "image", "shape": [1, 1, SIZE, SIZE], "range": [-1024, 1024]},
        "labels": labels,
        "referenceImage": {
            "file": "testdata/downloaded/chest.dcm",
            "sha256": sha256(IMAGE_PATH),
            "preprocess": "bone bright, value / max * 2 - 1 times 1024, centre crop, cv2 INTER_AREA to 224",
        },
        "pytorchScores": {name: round(float(original[i]), 6) for i, name in enumerate(labels) if name},
        "onnxMaxAbsDiffAtExport": onnx_diff,
        "versions": {
            "torch": torch.__version__,
            "torchxrayvision": xrv.__version__,
            "onnx": onnx.__version__,
            "onnxruntime": onnxruntime.__version__,
            "opencv": cv2.__version__,
        },
    }
    REFERENCE_PATH.write_text(json.dumps(reference, indent=2) + "\n", encoding="utf-8")
    print(f"wrote {ONNX_PATH} ({ONNX_PATH.stat().st_size / 1e6:.1f} MB)")
    print(f"wrote {REFERENCE_PATH}")
    print(f"rewrite vs library forward: {rewrite_diff:.2e}; onnxruntime vs pytorch: {onnx_diff:.2e}")
    for name, score in reference["pytorchScores"].items():
        print(f"  {name:20s} {score:.4f}")


if __name__ == "__main__":
    main()
