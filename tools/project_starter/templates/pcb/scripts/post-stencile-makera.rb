#!/usr/bin/env ruby

input_file = ARGV[0]
power_level = (ARGV[1] || "20").to_i
x_offset = (ARGV[2] || 0.0).to_f
y_offset = (ARGV[3] || 0.0).to_f
speed = (ARGV[4] || 120).to_i
dwell_ms = (ARGV[5] || 150).to_i
repeat_count = [(ARGV[6] || 1).to_i, 1].max
off_dwell_ms = (ARGV[7] || 0).to_i
output_file = ARGV[8] || input_file.sub(%r{(^|/)flatcam(/|$)|(^|\\)flatcam(\\|$)}) { |m| m.tr("\\", "/").sub("flatcam", "cut") }

if input_file.nil?
  warn "Usage: ruby scripts/post-stencile-makera.rb flatcam/input.nc power x_offset y_offset speed dwell_ms repeat off_dwell_ms [output.nc]"
  exit 1
end

def dwell_line(ms)
  return nil if ms <= 0

  "G4 P#{format('%.3f', ms / 1000.0)}"
end

def offset_xy(line, x_offset, y_offset)
  return line unless x_offset != 0.0 || y_offset != 0.0
  return line unless line.match?(/^G0[01]\b/i)

  line = line.gsub(/X(-?\d+(?:\.\d+)?)/) { "X#{format('%.4f', Regexp.last_match(1).to_f + x_offset)}" }
  line.gsub(/Y(-?\d+(?:\.\d+)?)/) { "Y#{format('%.4f', Regexp.last_match(1).to_f + y_offset)}" }
end

def xy_from(line)
  x = line[/\bX(-?\d+(?:\.\d+)?)/, 1]
  y = line[/\bY(-?\d+(?:\.\d+)?)/, 1]
  return nil unless x && y

  [x.to_f, y.to_f]
end

def closed_contour?(first_xy, last_xy)
  return false unless first_xy && last_xy

  (first_xy[0] - last_xy[0]).abs <= 0.01 && (first_xy[1] - last_xy[1]).abs <= 0.01
end

def append_laser_on(output, power_level, dwell_ms)
  output << "M325 S#{power_level}"
  if (dwell = dwell_line(dwell_ms))
    output << dwell
  end
end

def append_laser_off(output, off_dwell_ms)
  output << "M325 S0"
  if (dwell = dwell_line(off_dwell_ms))
    output << dwell
  end
end

output = []
capturing = false
started = false
ended = false
segment = []
first_xy = nil
last_xy = nil
current_xy = nil
in_segment = false
skipped_repeats = 0

start_codes = [
  "G01 F3000",
  ";USER START SCRIPT",
  "M323",
  "M324",
  "M321",
  "G0 Z0",
  ";USER START SCRIPT",
  "",
  "G00 G17 G40 G21 G54",
  "G90",
  "M03",
  "M325 S0"
]

end_codes = [
  "M325 S0",
  "G0 Z15 F3000",
  "M322",
  "G28"
]

File.foreach(input_file) do |raw_line|
  line = raw_line.strip

  if !capturing
    if line.match?(/^M0?3\b/i)
      capturing = true
      started = true
      output.concat(start_codes)
    end
    next
  end

  if line.match?(/^M0?5\b/i)
    capturing = false
    ended = true
    next
  end

  next if line.match?(/^M0?3\b/i)
  next if line.empty?

  if line.match?(/^G0?1\s+.*Z-?\d/i)
    append_laser_on(output, power_level, dwell_ms)
    segment = []
    first_xy = current_xy
    last_xy = current_xy
    in_segment = true
    next
  end

  if line.match?(/^G0?0\s+Z2(?:\.0+)?/i)
    if repeat_count > 1
      if closed_contour?(first_xy, last_xy)
        2.upto(repeat_count) do |pass|
          output << "(stencile repeat pass #{pass} of #{repeat_count})"
          append_laser_off(output, off_dwell_ms)
          append_laser_on(output, power_level, dwell_ms)
          output.concat(segment)
        end
      else
        skipped_repeats += 1
      end
    end

    append_laser_off(output, off_dwell_ms)
    in_segment = false
    segment = []
    next
  end

  line = offset_xy(line, x_offset, y_offset)
  line = line.sub(/^G01 F120\.00\b/i, "G01 F#{speed}") if speed != 120

  if (xy = xy_from(line))
    current_xy = xy
    if in_segment
      first_xy ||= xy
      last_xy = xy
    end
  end

  if in_segment
    segment << line
  end

  output << line
end

raise "No M03/M3 start found in #{input_file}; refusing to write an empty stencil laser job" unless started
raise "No M05/M5 end found in #{input_file}; refusing to write a partial stencil laser job" unless ended

output.concat(end_codes)
File.open(output_file, "wb") { |file| file << output.join("\n") << "\n" }
puts "Wrote #{output_file} with #{output.size} lines at laser power #{power_level}, dwell #{dwell_ms} ms, repeat #{repeat_count}"
warn "Skipped repeats for #{skipped_repeats} open contours" if skipped_repeats.positive?

