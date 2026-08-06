#!/usr/bin/env ruby
require "fileutils"
require "optparse"

$stdout.sync = true

ROOT = File.expand_path(__dir__)
GERBER_READY_DIR = File.join(ROOT, "gerber", "ready")
FLATCAM_DIR = File.join(ROOT, "flatcam")

DEFAULT_FLATCAM_EXE = "C:/Users/taf2/Documents/FlatCAM/FlatCAM.exe"

STEP = {
  source_name: "02-top-copper",
  geometry_name: "02-top-copper_iso_combined",
  cnc_name: "02-top-copper_iso_combined_cnc",
  tool_dia: 0.2155,
  passes: 1,
  overlap_percent: 20,
  cut_z: -0.1,
  travel_z: 2,
  feedrate_xy: 120,
  feedrate_z: 60,
  feedrate_rapid: 1500,
  end_z: 15,
  preprocessor: "default"
}.freeze

options = {
  launch: true,
  backup: true,
  flatcam_exe: ENV["FLATCAM_EXE"] || DEFAULT_FLATCAM_EXE,
  output: File.join(FLATCAM_DIR, "step1-top-iso.nc"),
  script: File.join(FLATCAM_DIR, "prepare-step1-top-iso.FlatScript"),
  project: File.join(ROOT, "Project_step1_top_iso.FlatPrj"),
  status: File.join(FLATCAM_DIR, "prepare-step1-top-iso.status.txt"),
  timeout: 300
}

OptionParser.new do |parser|
  parser.banner = "Usage: ruby prepare-step1.rb [options]"

  parser.on("--no-launch", "Write the FlatCAM script but do not launch FlatCAM.") do
    options[:launch] = false
  end

  parser.on("--no-backup", "Do not save a reference copy before FlatCAM overwrites the output.") do
    options[:backup] = false
  end

  parser.on("--output PATH", "G-code output path. Default: flatcam/step1-top-iso.nc") do |path|
    options[:output] = File.expand_path(path, ROOT)
  end

  parser.on("--script PATH", "FlatCAM shell script path. Default: flatcam/prepare-step1-top-iso.FlatScript") do |path|
    options[:script] = File.expand_path(path, ROOT)
  end

  parser.on("--flatcam-exe PATH", "FlatCAM executable path. Default: #{DEFAULT_FLATCAM_EXE}") do |path|
    options[:flatcam_exe] = path
  end

  parser.on("--timeout SECONDS", Integer, "Seconds to wait for FlatCAM output. Default: 300") do |seconds|
    options[:timeout] = seconds
  end

  parser.on("-h", "--help", "Show this help.") do
    puts parser
    exit
  end
end.parse!

def flatcam_path(path)
  expanded = File.expand_path(path).tr("\\", "/")
  if (match = expanded.match(%r{\A/cygdrive/([A-Za-z])(/.*)?\z}))
    drive = match[1].upcase
    rest = match[2] || ""
    "#{drive}:#{rest}"
  else
    expanded
  end
end

def filesystem_path(path)
  normalized = path.to_s.tr("\\", "/")
  if RUBY_PLATFORM.match?(/cygwin/i) && (match = normalized.match(%r{\A([A-Za-z]):(/.*)?\z}))
    "/cygdrive/#{match[1].downcase}#{match[2] || ""}"
  else
    path
  end
end

def tcl_quote(value)
  "\"#{flatcam_path(value).gsub('"', '\\"')}\""
end

def unique_backup_path(output)
  base = File.join(File.dirname(output), "#{File.basename(output, ".*")}.reference#{File.extname(output)}")
  return base unless File.exist?(base)

  stamp = Time.now.strftime("%Y%m%d-%H%M%S")
  File.join(File.dirname(output), "#{File.basename(output, ".*")}.reference-#{stamp}#{File.extname(output)}")
end

def flatcam_running?
  return false unless Gem.win_platform? || RUBY_PLATFORM.match?(/cygwin|mingw|mswin/i)

  output = IO.popen(["tasklist.exe", "/FI", "IMAGENAME eq FlatCAM.exe"], err: File::NULL, &:read)
  output.match?(/FlatCAM\.exe/i)
end

def flatcam_pids
  return [] unless Gem.win_platform? || RUBY_PLATFORM.match?(/cygwin|mingw|mswin/i)

  output = IO.popen(["tasklist.exe", "/FI", "IMAGENAME eq FlatCAM.exe", "/FO", "CSV", "/NH"], err: File::NULL, &:read)
  output.each_line.filter_map do |line|
    fields = line.strip.split(/","/).map { |field| field.delete_prefix('"').delete_suffix('"') }
    next unless fields[0]&.casecmp("FlatCAM.exe")&.zero?

    Integer(fields[1], exception: false)
  end
end

def stop_flatcam_pids(pids)
  pids.each do |pid|
    system("taskkill.exe", "/PID", pid.to_s, "/F", out: File::NULL, err: File::NULL)
  end
end

def wait_for_flatcam_output(output, status, timeout)
  deadline = Time.now + timeout
  last_status = nil

  while Time.now < deadline
    last_status = File.read(status).strip if File.exist?(status)
    return true if File.exist?(output) && last_status&.include?("done")
    raise "FlatCAM reported an error:\n#{last_status}" if last_status&.include?("error:")

    sleep 2
  end

  status_note = File.exist?(status) ? File.read(status).strip : "status file was not created"
  raise "Timed out waiting for #{flatcam_path(output)}.\nFlatCAM status: #{status_note}"
end

def compare_after_run(reference, output)
  return unless reference && File.exist?(reference) && File.exist?(output)

  scrub = lambda do |path|
    File.readlines(path).reject { |line| line.start_with?("(Created on ") }
  end

  ref_lines = scrub.call(reference)
  out_lines = scrub.call(output)

  if ref_lines == out_lines
    puts "Compare: newly generated output matches previous #{reference.sub(ROOT + File::SEPARATOR, "")} except timestamp."
    return
  end

  first_diff = [ref_lines.length, out_lines.length].max.times.find { |i| ref_lines[i] != out_lines[i] }
  puts "Compare: newly generated output differs from previous #{reference.sub(ROOT + File::SEPARATOR, "")}."
  puts "  Reference lines: #{ref_lines.length}; generated lines: #{out_lines.length}"
  if first_diff
    puts "  First differing line after timestamp scrub: #{first_diff + 1}"
    puts "  Reference: #{(ref_lines[first_diff] || '<missing>').strip}"
    puts "  Generated:  #{(out_lines[first_diff] || '<missing>').strip}"
  end
end

top_copper = File.join(GERBER_READY_DIR, "Gerber_TopLayer.GTL")
raise "Missing prepared top copper Gerber: #{top_copper}" unless File.exist?(top_copper)

FileUtils.mkdir_p(FLATCAM_DIR)
FileUtils.mkdir_p(File.dirname(options[:script]))
FileUtils.mkdir_p(File.dirname(options[:output]))
FileUtils.rm_f(options[:status])

reference = nil
if options[:backup] && File.exist?(options[:output])
  reference = unique_backup_path(options[:output])
  FileUtils.cp(options[:output], reference)
end
FileUtils.rm_f(options[:output])

support_gerbers = [
  ["00-copper-stock", Dir.glob(File.join(GERBER_READY_DIR, "Copper_Stock_*.GKO")).first],
  ["01-board-outline", File.join(GERBER_READY_DIR, "Gerber_BoardOutlineLayer.GKO")]
].select { |_name, path| path && File.exist?(path) }

File.open(options[:script], "w") do |file|
  file << "# Generated by prepare-step1.rb.\n"
  file << "# Step 1: top copper isolation for Carvera/Makera post-processing.\n"
  file << "# Known-good target: flatcam/step1-top-iso.nc\n\n"
  file << "set STATUS_FILE #{tcl_quote(options[:status])}\n"
  file << "set status [open $STATUS_FILE w]\n"
  file << "puts $status \"started prepare-step1\"\n"
  file << "close $status\n"
  file << "set PREPARE_STEP1_ERROR 0\n"
  file << "if {[catch {\n"
  file << "puts \"Preparing step 1 top isolation: #{STEP[:tool_dia]} mm tool, #{STEP[:overlap_percent]}% overlap\"\n"
  support_gerbers.each do |name, path|
    file << "open_gerber #{tcl_quote(path)} -outname \"#{name}\"\n"
  end
  file << "open_gerber #{tcl_quote(top_copper)} -outname \"#{STEP[:source_name]}\"\n"
  file << "isolate \"#{STEP[:source_name]}\""
  file << " -dia #{STEP[:tool_dia]}"
  file << " -passes #{STEP[:passes]}"
  file << " -overlap #{STEP[:overlap_percent]}"
  file << " -combine True"
  file << " -iso_type 2"
  file << " -outname \"#{STEP[:geometry_name]}\"\n"
  file << "cncjob \"#{STEP[:geometry_name]}\""
  file << " -dia #{STEP[:tool_dia]}"
  file << " -z_cut #{STEP[:cut_z]}"
  file << " -z_move #{STEP[:travel_z]}"
  file << " -feedrate #{STEP[:feedrate_xy]}"
  file << " -feedrate_z #{STEP[:feedrate_z]}"
  file << " -feedrate_rapid #{STEP[:feedrate_rapid]}"
  file << " -toolchangez #{STEP[:end_z]}"
  file << " -toolchangexy 0,0"
  file << " -endz #{STEP[:end_z]}"
  file << " -spindlespeed 0"
  file << " -pp #{STEP[:preprocessor]}"
  file << " -outname \"#{STEP[:cnc_name]}\"\n"
  file << "write_gcode \"#{STEP[:cnc_name]}\" #{tcl_quote(options[:output])}\n"
  file << "set status [open $STATUS_FILE w]\n"
  file << "puts $status \"done #{flatcam_path(options[:output])}\"\n"
  file << "close $status\n"
  file << "puts \"Wrote #{flatcam_path(options[:output])}\"\n"
  file << "} err]} {\n"
  file << "set status [open $STATUS_FILE w]\n"
  file << "puts $status \"error: $err\"\n"
  file << "close $status\n"
  file << "set PREPARE_STEP1_ERROR 1\n"
  file << "}\n"
end

puts "Project root: #{flatcam_path(ROOT)}"
puts "FlatCAM step script: #{options[:script].sub(ROOT + File::SEPARATOR, "")}"
puts "Step 1 output: #{options[:output].sub(ROOT + File::SEPARATOR, "")}"
puts "FlatCAM status file: #{options[:status].sub(ROOT + File::SEPARATOR, "")}"
puts "Reference backup: #{reference.sub(ROOT + File::SEPARATOR, "")}" if reference

unless options[:launch]
  puts "Launch skipped. Run FlatCAM with:"
  puts "  #{flatcam_path(options[:flatcam_exe])} --shellfile=#{flatcam_path(options[:script])}"
  exit
end

if flatcam_running?
  warn "FlatCAM.exe is already running. Close all FlatCAM windows/processes before running this automation."
  exit 1
end

flatcam_exe = filesystem_path(options[:flatcam_exe])
raise "FlatCAM executable not found: #{flatcam_path(options[:flatcam_exe])}" unless File.exist?(flatcam_exe)

puts "Launching FlatCAM beta..."
before_pids = flatcam_pids
pid = spawn(flatcam_exe, "--shellfile=#{flatcam_path(options[:script])}", out: :out, err: :err)
Process.detach(pid)

puts "Waiting up to #{options[:timeout]} seconds for FlatCAM to write the output..."
begin
  wait_for_flatcam_output(options[:output], options[:status], options[:timeout])
ensure
  unless ENV["KEEP_FLATCAM_OPEN"] == "1"
    new_pids = flatcam_pids - before_pids
    stop_flatcam_pids(new_pids)
  end
end
compare_after_run(reference, options[:output])

