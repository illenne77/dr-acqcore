#include "acq/marker.h"

#include <cmath>
#include <vector>

#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>

#include "acq/error.h"

namespace acq {

namespace {

struct Vertex {
    double x;
    double y;
};

constexpr double kAspectL = 0.60;
constexpr double kAspectR = 0.66;

// L: 위에서 내려와 오른쪽으로.
constexpr Vertex kOutlineL[] = {{0.0, 0.0}, {0.0, 1.0}, {0.60, 1.0}};

// R: 아래에서 올라가 둥근 머리를 돌고, 가운데 줄을 되짚어 다리를 내린다.
constexpr Vertex kOutlineR[] = {
    {0.0, 1.0},  {0.0, 0.0},  {0.40, 0.0}, {0.58, 0.07}, {0.66, 0.25}, {0.58, 0.43},
    {0.40, 0.50}, {0.0, 0.50}, {0.34, 0.50}, {0.66, 1.0},
};

struct Shape {
    const Vertex* vertices;
    std::size_t count;
    double aspect;
};

Shape shapeOf(char letter) {
    switch (letter) {
    case 'L':
        return {kOutlineL, std::size(kOutlineL), kAspectL};
    case 'R':
        return {kOutlineR, std::size(kOutlineR), kAspectR};
    default:
        throw EngineError(ErrorCode::InvalidArgument, "좌우 표시 글자는 L 또는 R입니다.");
    }
}

} // namespace

std::size_t markerOutline(char letter, double* xy, std::size_t capacity) {
    const Shape shape = shapeOf(letter);
    if (xy == nullptr) {
        return shape.count;
    }
    if (capacity < shape.count) {
        throw EngineError(ErrorCode::InvalidArgument, "글자 모양을 담을 자리가 모자랍니다.");
    }
    for (std::size_t i = 0; i < shape.count; ++i) {
        xy[2 * i] = shape.vertices[i].x;
        xy[2 * i + 1] = shape.vertices[i].y;
    }
    return shape.count;
}

double markerAspect(char letter) {
    return shapeOf(letter).aspect;
}

void drawMarker(ImageBuffer& image, const MarkerSpec& spec) {
    if (image.empty()) {
        throw EngineError(ErrorCode::InvalidArgument, "글자를 새길 영상이 비어 있습니다.");
    }
    const Shape shape = shapeOf(spec.letter);
    if (!std::isfinite(spec.centerX) || !std::isfinite(spec.centerY) || !std::isfinite(spec.height) || spec.height < 8.0) {
        throw EngineError(ErrorCode::InvalidArgument, "글자의 위치나 높이가 잘못됐습니다(높이는 8화소 이상).");
    }
    // 아주 먼 좌표는 그릴 것이 없다. 정수 변환에서 넘치지 않게 여기서 끝낸다.
    const double reach = spec.height * 2.0;
    if (spec.centerX < -reach || spec.centerY < -reach ||
        spec.centerX > image.width() + reach || spec.centerY > image.height() + reach || spec.height > 4.0 * ImageBuffer::kMaxDimension) {
        return;
    }

    const double left = spec.centerX - shape.aspect * spec.height / 2.0;
    const double top = spec.centerY - spec.height / 2.0;
    std::vector<cv::Point> points;
    points.reserve(shape.count);
    for (std::size_t i = 0; i < shape.count; ++i) {
        points.emplace_back(static_cast<int>(std::lround(left + shape.vertices[i].x * spec.height)),
                            static_cast<int>(std::lround(top + shape.vertices[i].y * spec.height)));
    }

    cv::Mat target(image.height(), image.width(), CV_16UC1, image.data(), image.strideBytes());
    const int stroke = std::max(1, static_cast<int>(std::lround(spec.height * kMarkerStrokeRatio)));
    const int outline = std::max(stroke + 2, static_cast<int>(std::lround(spec.height * kMarkerOutlineRatio)));
    const std::vector<std::vector<cv::Point>> lines{points};
    // 16비트 영상에는 계단 없는 선(LINE_AA)을 쓸 수 없다. 8방향 연결 선으로 그린다.
    cv::polylines(target, lines, false, cv::Scalar(65535 - spec.value), outline, cv::LINE_8);
    cv::polylines(target, lines, false, cv::Scalar(spec.value), stroke, cv::LINE_8);
}

} // namespace acq
