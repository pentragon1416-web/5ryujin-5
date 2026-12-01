"""Unityから書き出した特徴量JSON Linesで方策・価値モデルを学習します。"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import math
import random
from collections.abc import Callable
from pathlib import Path

from model import MOVE_FEATURE_COUNT, STATE_FEATURE_COUNT, PolicyValueModel, average_loss


MODEL_VERSION = "goryujin-policy-value-v1"
RULES_VERSION = "goryujin-rules-v1"
STATE_VERSION = "goryujin-state-v1"
ACTION_VERSION = "goryujin-action-v1"
TRAINING_DATA_VERSION = "goryujin-training-data-v1"


def _finite_vector(value: object, size: int, name: str) -> list[float]:
    if not isinstance(value, list) or len(value) != size:
        raise ValueError(f"{name}は{size}個の配列である必要があります。")
    result = [float(item) for item in value]
    if not all(math.isfinite(item) for item in result):
        raise ValueError(f"{name}に有限でない数値があります。")
    return result


def load_dataset(path: Path) -> list[dict]:
    metadata: dict | None = None
    samples: list[dict] = []
    with path.open("r", encoding="utf-8-sig") as source:
        for line_number, line in enumerate(source, 1):
            if not line.strip():
                continue
            value = json.loads(line)
            record_type = value.get("recordType")
            if record_type == "metadata":
                if metadata is not None:
                    raise ValueError("metadataが複数あります。")
                metadata = value
                continue
            if record_type != "sample":
                raise ValueError(f"{line_number}行目のrecordTypeが不正です。")

            state = _finite_vector(value.get("state"), STATE_FEATURE_COUNT, "state")
            policy = value.get("policy")
            if not isinstance(policy, list) or not policy:
                raise ValueError(f"{line_number}行目のpolicyが空です。")
            moves = [_finite_vector(item.get("move"), MOVE_FEATURE_COUNT, "move") for item in policy]
            targets = [float(item.get("probability")) for item in policy]
            total = sum(targets)
            if not all(math.isfinite(item) and item >= 0.0 for item in targets) or total <= 0.0:
                raise ValueError(f"{line_number}行目の方策確率が不正です。")
            targets = [item / total for item in targets]
            outcome = float(value.get("value"))
            if outcome not in (-1.0, 1.0):
                raise ValueError(f"{line_number}行目のvalueは-1または+1である必要があります。")
            samples.append({"state": state, "moves": moves, "targets": targets, "value": outcome})

    if metadata is None:
        raise ValueError("metadataがありません。")
    expected = {
        "formatVersion": 1,
        "trainingDataVersion": TRAINING_DATA_VERSION,
        "rulesVersion": RULES_VERSION,
        "stateVersion": STATE_VERSION,
        "actionVersion": ACTION_VERSION,
        "stateFeatureCount": STATE_FEATURE_COUNT,
        "moveFeatureCount": MOVE_FEATURE_COUNT,
    }
    for name, expected_value in expected.items():
        if metadata.get(name) != expected_value:
            raise ValueError(f"{name}が未対応です: {metadata.get(name)!r}")
    if not samples:
        raise ValueError("学習サンプルがありません。")
    return samples


def load_datasets(paths: list[Path]) -> list[dict]:
    """複数の学習用JSON Linesを、1つのデータ集合として読み込みます。"""
    if not paths:
        raise ValueError("学習データが指定されていません。")
    samples: list[dict] = []
    for path in paths:
        samples.extend(load_dataset(path))
    return samples


def collect_input_paths(
    primary_input: Path,
    additional_inputs: list[Path],
    additional_input_directories: list[Path],
) -> list[Path]:
    """明示されたファイルと、指定フォルダー直下のJSON Linesを集めます。"""
    candidates = [primary_input, *additional_inputs]
    for directory in additional_input_directories:
        if not directory.is_dir():
            raise ValueError(f"追加学習データフォルダーがありません: {directory}")
        candidates.extend(sorted(directory.glob("*.jsonl")))

    result: list[Path] = []
    seen: set[Path] = set()
    for path in candidates:
        resolved = path.resolve()
        if resolved in seen:
            continue
        if not resolved.is_file():
            raise ValueError(f"学習データファイルがありません: {path}")
        seen.add(resolved)
        result.append(resolved)
    if not result:
        raise ValueError("読み込める学習データがありません。")
    return result


def train(
    samples: list[dict],
    hidden_size: int,
    epochs: int,
    learning_rate: float,
    l2: float,
    seed: int,
    initial_model: PolicyValueModel | None = None,
    progress: Callable[[int, int], None] | None = None,
) -> tuple[PolicyValueModel, tuple[float, float], tuple[float, float]]:
    model = initial_model if initial_model is not None else PolicyValueModel(hidden_size, seed)
    if progress is not None:
        progress(0, epochs)
    initial = average_loss(model, samples)
    order = list(range(len(samples)))
    rng = random.Random(seed)
    for epoch in range(epochs):
        rng.shuffle(order)
        for index in order:
            sample = samples[index]
            model.train_sample(
                sample["state"],
                sample["moves"],
                sample["targets"],
                sample["value"],
                learning_rate,
                l2,
            )
        if progress is not None:
            progress(epoch + 1, epochs)
        if epoch == 0 or (epoch + 1) % max(1, epochs // 10) == 0:
            policy_loss, value_loss = average_loss(model, samples)
            print(
                f"epoch {epoch + 1:>5}/{epochs}: "
                f"policy={policy_loss:.6f}, value={value_loss:.6f}",
                flush=True,
            )
    return model, initial, average_loss(model, samples)


def save_model(
    path: Path,
    model: PolicyValueModel,
    samples: list[dict],
    model_id: str,
    seed: int,
    epochs: int,
    learning_rate: float,
    l2: float,
    resumed_from: str | None = None,
) -> None:
    verification_sample = samples[0]
    value, policy = model.predict(verification_sample["state"], verification_sample["moves"])
    payload = {
        "formatVersion": 1,
        "id": model_id,
        "modelVersion": MODEL_VERSION,
        "rulesVersion": RULES_VERSION,
        "stateVersion": STATE_VERSION,
        "actionVersion": ACTION_VERSION,
        "stateFeatureCount": STATE_FEATURE_COUNT,
        "moveFeatureCount": MOVE_FEATURE_COUNT,
        "hiddenSize": model.hidden_size,
        "createdUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "training": {
            "sampleCount": len(samples),
            "seed": seed,
            "epochs": epochs,
            "learningRate": learning_rate,
            "l2": l2,
            "resumedFrom": resumed_from,
        },
        "value": model.value.as_dict(),
        "policy": model.policy.as_dict(),
        "verification": {
            "state": verification_sample["state"],
            "moves": verification_sample["moves"],
            "value": value,
            "policy": policy,
        },
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as output:
        json.dump(payload, output, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
        output.write("\n")


def main() -> int:
    parser = argparse.ArgumentParser(description="五竜陣の方策・価値モデルを学習します。")
    parser.add_argument("input", type=Path, help="Unityが書き出した学習用JSON Lines")
    parser.add_argument("output", type=Path, help="Unityで読み込むモデルJSON")
    parser.add_argument(
        "--additional-input",
        action="append",
        type=Path,
        default=[],
        help="追加で読み込む学習用JSON Lines。複数回指定できます。",
    )
    parser.add_argument(
        "--additional-input-directory",
        action="append",
        type=Path,
        default=[],
        help="直下の*.jsonlを追加で読み込むフォルダー。複数回指定できます。",
    )
    parser.add_argument("--epochs", type=int, default=100)
    parser.add_argument("--hidden-size", type=int, default=16)
    parser.add_argument("--learning-rate", type=float, default=0.02)
    parser.add_argument("--l2", type=float, default=1e-6)
    parser.add_argument("--seed", type=int, default=20261010)
    parser.add_argument("--model-id", default="policy-value-candidate-v1")
    parser.add_argument(
        "--resume-from",
        type=Path,
        help="このモデルをチェックポイントとして読み込み、続きから学習します。",
    )
    parser.add_argument(
        "--overfit-check",
        action="store_true",
        help="最終損失が初期損失の25%未満にならなければ失敗にします。",
    )
    args = parser.parse_args()
    if args.epochs <= 0 or args.hidden_size <= 0 or args.learning_rate <= 0.0 or args.l2 < 0.0:
        parser.error("epochs、hidden-size、learning-rateは正、l2は0以上で指定してください。")

    input_paths = collect_input_paths(
        args.input,
        args.additional_input,
        args.additional_input_directory,
    )
    samples = load_datasets(input_paths)
    print(f"学習データ: {len(input_paths)}ファイル、{len(samples)}局面")
    initial_model = None
    if args.resume_from is not None:
        payload = json.loads(args.resume_from.read_text(encoding="utf-8-sig"))
        expected_versions = {
            "formatVersion": 1,
            "modelVersion": MODEL_VERSION,
            "rulesVersion": RULES_VERSION,
            "stateVersion": STATE_VERSION,
            "actionVersion": ACTION_VERSION,
            "stateFeatureCount": STATE_FEATURE_COUNT,
            "moveFeatureCount": MOVE_FEATURE_COUNT,
        }
        for name, expected_value in expected_versions.items():
            if payload.get(name) != expected_value:
                raise ValueError(f"再開モデルの{name}が未対応です: {payload.get(name)!r}")
        initial_model = PolicyValueModel.from_dict(payload)
        if initial_model.hidden_size != args.hidden_size:
            print(
                "再開モデルのhiddenSizeを使用します: "
                f"{initial_model.hidden_size} (--hidden-size={args.hidden_size}は初回学習専用)"
            )
    model, initial, final = train(
        samples,
        args.hidden_size,
        args.epochs,
        args.learning_rate,
        args.l2,
        args.seed,
        initial_model,
        progress=lambda completed, total: print(
            f"PROGRESS epoch {completed} {total}",
            flush=True,
        ),
    )
    print(
        f"initial total={sum(initial):.6f}, final total={sum(final):.6f}, "
        f"samples={len(samples)}"
    )
    if args.overfit_check and sum(final) >= sum(initial) * 0.25:
        raise SystemExit("過学習確認に失敗しました。epoch数またはlearning-rateを調整してください。")
    save_model(
        args.output,
        model,
        samples,
        args.model_id,
        args.seed,
        args.epochs,
        args.learning_rate,
        args.l2,
        str(args.resume_from) if args.resume_from is not None else None,
    )
    print(f"モデルを保存しました: {args.output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
