# Exports the public chest X-ray classifier to ONNX and records PyTorch reference scores.
# The ONNX file has two outputs: "scores" and "cam" (class activation maps, one 7x7 map per output).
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
import torch.nn.functional as F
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
    assignment so that it exports to ONNX. Outputs without a trained label stay at 0.5.

    Second output: class activation maps (Zhou et al., "Learning Deep Features for Discriminative
    Localization", CVPR 2016). The network ends in ReLU -> global average pool -> one linear layer,
    so the logit of class c is  bias_c + mean over (y, x) of  sum_k w[c, k] * a[k, y, x].
    The map is that inner sum, computed here as a 1x1 convolution with the classifier weights."""

    def __init__(self, model):
        super().__init__()
        self.model = model
        thresholds = model.op_threshs.detach().clone().float()
        valid = ~torch.isnan(thresholds)
        self.register_buffer("valid", valid)
        self.register_buffer("thresholds", torch.where(valid, thresholds, torch.full_like(thresholds, 0.5)))

    def forward(self, x):
        activations = torch.relu(self.model.features(x))                       # N x 1024 x 7 x 7
        pooled = F.adaptive_avg_pool2d(activations, (1, 1)).flatten(1)        # same as features2
        cam = F.conv2d(activations, self.model.classifier.weight[:, :, None, None])  # N x 18 x 7 x 7
        p = torch.sigmoid(self.model.classifier(pooled))
        t = self.thresholds
        low = p / (t * 2)
        high = 1.0 - (1.0 - p) / ((1.0 - t) * 2)
        y = torch.where(p < t, low, high)
        return torch.where(self.valid, y, torch.full_like(y, 0.5)), cam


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
        rewritten, cam = export(x)            # the export-friendly rewrite
        rewritten, cam = rewritten[0].numpy(), cam[0].numpy()
        logits = model.classifier(model.features2(x))[0].numpy()
    trained = [i for i, name in enumerate(labels) if name]
    rewrite_diff = float(np.max(np.abs(original[trained] - rewritten[trained])))
    if rewrite_diff > 1e-6:
        sys.exit(f"export rewrite differs from the library forward by {rewrite_diff}")
    # The maps must add up to the logits: mean over the map plus the bias.
    cam_identity = float(np.max(np.abs(cam.mean(axis=(1, 2)) + model.classifier.bias.detach().numpy() - logits)))
    if cam_identity > 1e-4:
        sys.exit(f"class activation maps do not add up to the logits (off by {cam_identity})")

    torch.onnx.export(export, (x,), str(ONNX_PATH), input_names=["image"], output_names=["scores", "cam"],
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
    onnx_scores, onnx_cam = session.run(["scores", "cam"], {"image": x.numpy()})
    onnx_scores, onnx_cam = onnx_scores[0], onnx_cam[0]
    onnx_diff = float(np.max(np.abs(onnx_scores[trained] - original[trained])))
    onnx_cam_diff = float(np.max(np.abs(onnx_cam[trained] - cam[trained])))
    cam_index = max(trained, key=lambda i: original[i])  # the map of the highest-scoring finding is the reference

    weights_file = next((DOWNLOADS / "xrv-cache").glob("nih-densenet121*.pt"))
    if REFERENCE_PATH.exists():
        # The committed reference pins the weights file. A different file means different scores.
        pinned = json.loads(REFERENCE_PATH.read_text(encoding="utf-8")).get("weightsSha256")
        if pinned and pinned != sha256(weights_file):
            sys.exit(f"{weights_file.name}: sha256 differs from the one pinned in {REFERENCE_PATH.name}")
        # Adding an output must not move the scores that are already recorded.
        before = json.loads(REFERENCE_PATH.read_text(encoding="utf-8")).get("pytorchScores", {})
        moved = max((abs(before[name] - float(original[i])) for i, name in enumerate(labels) if name in before), default=0.0)
        if moved > 2e-6:
            sys.exit(f"scores moved by {moved} against {REFERENCE_PATH.name}; delete that file if this is intended")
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
        "cam": {
            "output": "cam",
            "shape": [1, len(labels), int(cam.shape[1]), int(cam.shape[2])],
            "method": "class activation map (Zhou et al., CVPR 2016): classifier weights applied to the last ReLU feature map",
            "logitIdentityMaxAbsError": cam_identity,
            "referenceLabel": labels[cam_index],
            "pytorchMap": [round(float(v), 5) for v in cam[cam_index].reshape(-1)],
            "onnxMaxAbsDiffAtExport": onnx_cam_diff,
        },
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
    print(f"cam: sums to logits within {cam_identity:.2e}; onnxruntime vs pytorch: {onnx_cam_diff:.2e}; "
          f"reference map {labels[cam_index]} range {cam[cam_index].min():.3f}..{cam[cam_index].max():.3f}")
    for name, score in reference["pytorchScores"].items():
        print(f"  {name:20s} {score:.4f}")


if __name__ == "__main__":
    main()
