# Shared helpers for EasyEDA Gerber/Excellon preparation.

module PcbCommon
  module_function

  def gerber_decimals(filename)
    line = File.foreach(filename).find { |l| l.match?(/%FSLA?X\d(\d)Y\d(\d)\*%/) }
    return 5 unless line

    match = line.match(/%FSLA?X\d(\d)Y\d(\d)\*%/)
    x_decimals = match[1].to_i
    y_decimals = match[2].to_i
    raise "X/Y decimal precision mismatch in #{filename}: #{line.strip}" if x_decimals != y_decimals

    x_decimals
  end

  def drill_decimals(filename)
    line = File.foreach(filename).find { |l| l.match?(/FILE_FORMAT=(\d+):(\d+)/) }
    return 3 unless line

    line.match(/FILE_FORMAT=(\d+):(\d+)/)[2].to_i
  end

  def scale(decimals)
    10**decimals
  end

  def mm_to_units(mm, decimals)
    (Float(mm) * scale(decimals)).round
  end

  def format_units(value, minimum_width: 0)
    int_value = value.round
    sign = int_value.negative? ? "-" : ""
    digits = int_value.abs.to_s
    digits = digits.rjust(minimum_width, "0") if minimum_width.positive?
    "#{sign}#{digits}"
  end

  def coordinate_range(filename, axis, skip_percent: true)
    min_x, max_x, min_y, max_y = path_bounds(filename, skip_percent: skip_percent)
    axis.to_s.downcase == "x" ? [min_x, max_x] : [min_y, max_y]
  end

  def board_bounds(filename)
    path_bounds(filename, skip_percent: true)
  end

  def path_bounds(filename, skip_percent: true)
    bounds = Bounds.new
    current_x = nil
    current_y = nil
    mode = "G01"

    File.foreach(filename) do |line|
      next if skip_percent && line.start_with?("%")

      normalized = line.strip.upcase
      mode_match = normalized.match(/\bG0?[123](?=[^0-9]|$)/)
      mode = mode_match[0] if mode_match

      x = coordinate(normalized, "X")
      y = coordinate(normalized, "Y")
      i = coordinate(normalized, "I")
      j = coordinate(normalized, "J")
      draw = normalized.match?(/D0?1\*/) || normalized.match?(/\bG0?[123](?=[^0-9]|$)/)
      move = normalized.match?(/D0?2\*/) || normalized.match?(/\bG0?0(?=[^0-9]|$)/)
      flash = normalized.match?(/D0?3\*/)
      next unless x || y || i || j || draw || move || flash

      target_x = x || current_x
      target_y = y || current_y

      if current_x && current_y && target_x && target_y && draw && %w[G02 G2 G03 G3].include?(mode) && (i || j)
        bounds.add_arc(current_x, current_y, target_x, target_y, i || 0, j || 0, mode)
      elsif target_x && target_y
        bounds.add_point(target_x, target_y)
      end

      current_x = target_x if target_x
      current_y = target_y if target_y
    end

    raise "No coordinates found in #{filename}" unless bounds.found?

    bounds.to_a
  end

  def coordinate(line, axis)
    match = line.match(/#{axis}(-?\d+)/)
    match && match[1].to_i
  end

  class Bounds
    TAU = Math::PI * 2

    def initialize
      @min_x = Float::INFINITY
      @max_x = -Float::INFINITY
      @min_y = Float::INFINITY
      @max_y = -Float::INFINITY
    end

    def add_point(x, y)
      @min_x = x if x < @min_x
      @max_x = x if x > @max_x
      @min_y = y if y < @min_y
      @max_y = y if y > @max_y
    end

    def add_arc(start_x, start_y, end_x, end_y, i_offset, j_offset, mode)
      center_x = start_x + i_offset
      center_y = start_y + j_offset
      radius = Math.hypot(start_x - center_x, start_y - center_y)
      add_point(start_x, start_y)
      add_point(end_x, end_y)
      return if radius.zero?

      if start_x == end_x && start_y == end_y
        add_point(center_x - radius, center_y - radius)
        add_point(center_x + radius, center_y + radius)
        return
      end

      start_angle = Math.atan2(start_y - center_y, start_x - center_x)
      end_angle = Math.atan2(end_y - center_y, end_x - center_x)
      clockwise = %w[G02 G2].include?(mode)

      [0, Math::PI / 2, Math::PI, 3 * Math::PI / 2].each do |angle|
        next unless angle_on_arc?(angle, start_angle, end_angle, clockwise)

        add_point(center_x + radius * Math.cos(angle), center_y + radius * Math.sin(angle))
      end
    end

    def found?
      @min_x.finite?
    end

    def to_a
      [@min_x, @max_x, @min_y, @max_y].map(&:round)
    end

    private

    def angle_on_arc?(angle, start_angle, end_angle, clockwise)
      if clockwise
        normalize(start_angle - angle) <= normalize(start_angle - end_angle)
      else
        normalize(angle - start_angle) <= normalize(end_angle - start_angle)
      end
    end

    def normalize(angle)
      angle %= TAU
      angle.negative? ? angle + TAU : angle
    end
  end
end

