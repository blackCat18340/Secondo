package com.screenbridge.client;

import android.graphics.Path;

import java.util.ArrayList;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

final class SvgPathParser {
    private static final Pattern TOKEN = Pattern.compile(
        "[A-Za-z]|[-+]?(?:\\d*\\.\\d+|\\d+\\.?)(?:[eE][-+]?\\d+)?"
    );

    private SvgPathParser() {
    }

    static Path parse(String data) {
        Path path = new Path();
        List<String> tokens = tokens(data);
        int index = 0;
        char command = ' ';
        float x = 0f;
        float y = 0f;
        float startX = 0f;
        float startY = 0f;
        float controlX = 0f;
        float controlY = 0f;
        char previous = ' ';
        while (index < tokens.size()) {
            String token = tokens.get(index);
            if (isCommand(token)) {
                command = token.charAt(0);
                index++;
            } else if (command == ' ') {
                break;
            }
            boolean relative = Character.isLowerCase(command);
            char upper = Character.toUpperCase(command);
            int needed = parameters(upper);
            if (upper == 'Z') {
                path.close();
                x = startX;
                y = startY;
                previous = command;
                command = ' ';
                continue;
            }
            if (needed == 0 || index + needed > tokens.size()) {
                break;
            }
            float[] values = new float[needed];
            boolean complete = true;
            for (int i = 0; i < needed; i++) {
                if (isCommand(tokens.get(index + i))) {
                    complete = false;
                    break;
                }
                values[i] = Float.parseFloat(tokens.get(index + i));
            }
            if (!complete) {
                command = tokens.get(index).charAt(0);
                continue;
            }
            index += needed;
            switch (upper) {
                case 'M': {
                    float nx = coordinate(values[0], x, relative);
                    float ny = coordinate(values[1], y, relative);
                    path.moveTo(nx, ny);
                    x = nx;
                    y = ny;
                    startX = x;
                    startY = y;
                    command = relative ? 'l' : 'L';
                    break;
                }
                case 'L': {
                    x = coordinate(values[0], x, relative);
                    y = coordinate(values[1], y, relative);
                    path.lineTo(x, y);
                    break;
                }
                case 'H':
                    x = coordinate(values[0], x, relative);
                    path.lineTo(x, y);
                    break;
                case 'V':
                    y = coordinate(values[0], y, relative);
                    path.lineTo(x, y);
                    break;
                case 'C': {
                    float x1 = coordinate(values[0], x, relative);
                    float y1 = coordinate(values[1], y, relative);
                    float x2 = coordinate(values[2], x, relative);
                    float y2 = coordinate(values[3], y, relative);
                    float nx = coordinate(values[4], x, relative);
                    float ny = coordinate(values[5], y, relative);
                    path.cubicTo(x1, y1, x2, y2, nx, ny);
                    controlX = x2;
                    controlY = y2;
                    x = nx;
                    y = ny;
                    break;
                }
                case 'S': {
                    boolean reflect = Character.toUpperCase(previous) == 'C'
                        || Character.toUpperCase(previous) == 'S';
                    float x1 = reflect ? 2f * x - controlX : x;
                    float y1 = reflect ? 2f * y - controlY : y;
                    float x2 = coordinate(values[0], x, relative);
                    float y2 = coordinate(values[1], y, relative);
                    float nx = coordinate(values[2], x, relative);
                    float ny = coordinate(values[3], y, relative);
                    path.cubicTo(x1, y1, x2, y2, nx, ny);
                    controlX = x2;
                    controlY = y2;
                    x = nx;
                    y = ny;
                    break;
                }
                case 'Q': {
                    float cx = coordinate(values[0], x, relative);
                    float cy = coordinate(values[1], y, relative);
                    float nx = coordinate(values[2], x, relative);
                    float ny = coordinate(values[3], y, relative);
                    path.quadTo(cx, cy, nx, ny);
                    controlX = cx;
                    controlY = cy;
                    x = nx;
                    y = ny;
                    break;
                }
                case 'T': {
                    boolean reflect = Character.toUpperCase(previous) == 'Q'
                        || Character.toUpperCase(previous) == 'T';
                    float cx = reflect ? 2f * x - controlX : x;
                    float cy = reflect ? 2f * y - controlY : y;
                    float nx = coordinate(values[0], x, relative);
                    float ny = coordinate(values[1], y, relative);
                    path.quadTo(cx, cy, nx, ny);
                    controlX = cx;
                    controlY = cy;
                    x = nx;
                    y = ny;
                    break;
                }
                case 'A': {
                    float nx = coordinate(values[5], x, relative);
                    float ny = coordinate(values[6], y, relative);
                    arc(
                        path,
                        x,
                        y,
                        nx,
                        ny,
                        Math.abs(values[0]),
                        Math.abs(values[1]),
                        values[2],
                        values[3] != 0f,
                        values[4] != 0f
                    );
                    x = nx;
                    y = ny;
                    break;
                }
                default:
                    break;
            }
            previous = command;
        }
        return path;
    }

    private static void arc(
        Path path,
        float x0,
        float y0,
        float x1,
        float y1,
        float rx,
        float ry,
        float rotation,
        boolean large,
        boolean sweep
    ) {
        if (rx == 0f || ry == 0f || (x0 == x1 && y0 == y1)) {
            path.lineTo(x1, y1);
            return;
        }
        double phi = Math.toRadians(rotation % 360f);
        double cos = Math.cos(phi);
        double sin = Math.sin(phi);
        double dx = (x0 - x1) / 2.0;
        double dy = (y0 - y1) / 2.0;
        double xp = cos * dx + sin * dy;
        double yp = -sin * dx + cos * dy;
        double rx2 = rx * rx;
        double ry2 = ry * ry;
        double scale = xp * xp / rx2 + yp * yp / ry2;
        if (scale > 1.0) {
            double root = Math.sqrt(scale);
            rx *= root;
            ry *= root;
            rx2 = rx * rx;
            ry2 = ry * ry;
        }
        double numerator = Math.max(
            0.0,
            rx2 * ry2 - rx2 * yp * yp - ry2 * xp * xp
        );
        double denominator = rx2 * yp * yp + ry2 * xp * xp;
        double factor = denominator == 0.0
            ? 0.0
            : Math.sqrt(numerator / denominator);
        if (large == sweep) {
            factor = -factor;
        }
        double cxp = factor * rx * yp / ry;
        double cyp = factor * -ry * xp / rx;
        double cx = cos * cxp - sin * cyp + (x0 + x1) / 2.0;
        double cy = sin * cxp + cos * cyp + (y0 + y1) / 2.0;
        double start = angle(
            1.0,
            0.0,
            (xp - cxp) / rx,
            (yp - cyp) / ry
        );
        double extent = angle(
            (xp - cxp) / rx,
            (yp - cyp) / ry,
            (-xp - cxp) / rx,
            (-yp - cyp) / ry
        );
        if (!sweep && extent > 0.0) {
            extent -= Math.PI * 2.0;
        } else if (sweep && extent < 0.0) {
            extent += Math.PI * 2.0;
        }
        int segments = Math.max(
            1,
            (int)Math.ceil(Math.abs(extent) / (Math.PI / 2.0))
        );
        double step = extent / segments;
        for (int i = 0; i < segments; i++) {
            double a = start + i * step;
            cubicArc(path, cx, cy, rx, ry, phi, a, step);
        }
    }

    private static void cubicArc(
        Path path,
        double cx,
        double cy,
        double rx,
        double ry,
        double phi,
        double start,
        double extent
    ) {
        double end = start + extent;
        double alpha = 4.0 / 3.0 * Math.tan(extent / 4.0);
        double cosPhi = Math.cos(phi);
        double sinPhi = Math.sin(phi);
        double cosStart = Math.cos(start);
        double sinStart = Math.sin(start);
        double cosEnd = Math.cos(end);
        double sinEnd = Math.sin(end);
        double x1 = cx + rx * cosPhi * cosStart - ry * sinPhi * sinStart;
        double y1 = cy + rx * sinPhi * cosStart + ry * cosPhi * sinStart;
        double x2 = cx + rx * cosPhi * cosEnd - ry * sinPhi * sinEnd;
        double y2 = cy + rx * sinPhi * cosEnd + ry * cosPhi * sinEnd;
        double dx1 = -rx * cosPhi * sinStart - ry * sinPhi * cosStart;
        double dy1 = -rx * sinPhi * sinStart + ry * cosPhi * cosStart;
        double dx2 = -rx * cosPhi * sinEnd - ry * sinPhi * cosEnd;
        double dy2 = -rx * sinPhi * sinEnd + ry * cosPhi * cosEnd;
        path.cubicTo(
            (float)(x1 + alpha * dx1),
            (float)(y1 + alpha * dy1),
            (float)(x2 - alpha * dx2),
            (float)(y2 - alpha * dy2),
            (float)x2,
            (float)y2
        );
    }

    private static double angle(
        double ux,
        double uy,
        double vx,
        double vy
    ) {
        return Math.atan2(ux * vy - uy * vx, ux * vx + uy * vy);
    }

    private static float coordinate(float value, float current, boolean relative) {
        return relative ? current + value : value;
    }

    private static int parameters(char command) {
        switch (command) {
            case 'M':
            case 'L':
            case 'T':
                return 2;
            case 'H':
            case 'V':
                return 1;
            case 'C':
                return 6;
            case 'S':
            case 'Q':
                return 4;
            case 'A':
                return 7;
            case 'Z':
                return 0;
            default:
                return -1;
        }
    }

    private static boolean isCommand(String value) {
        return value.length() == 1
            && Character.isLetter(value.charAt(0));
    }

    private static List<String> tokens(String data) {
        List<String> result = new ArrayList<>();
        Matcher matcher = TOKEN.matcher(data == null ? "" : data);
        while (matcher.find()) {
            result.add(matcher.group());
        }
        return result;
    }
}
