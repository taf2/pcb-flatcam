#!/usr/bin/env ruby
require "fileutils"
require "optparse"

$stdout.sync = true

ROOT = File.expand_path("..", __dir__)
FLATCAM_DIR = File.join(ROOT, "flatcam")
DEFAULT_FLATCAM_EXE = "C:/Users/taf2/Documents/FlatCAM/FlatCAM.exe"

options = {
  script: nil,
  project: nil,
  status: nil,
  flatcam_exe: ENV["FLATCAM_EXE"] || DEFAULT_FLATCAM_EXE,
  timeout: 300,
  allow_running_flatcam: false,
  keep_open: ENV["KEEP_FLATCAM_OPEN"] == "1"
}

OptionParser.new do |parser|
  parser.banner = "Usage: ruby scripts/create-flatcam-project.rb [options]"

  parser.on("--script PATH", "FlatCAM load script. Default: newest flatcam/load_*.FlatScript.") do |path|
    options[:script] = path
  end

  parser.on("--project PATH", "Expected FlatCAM project output. Default: parsed from save_project.") do |path|
    options[:project] = path
  end

  parser.on("--status PATH", "Status file written by the FlatCAM script. Default: parsed from STATUS_FILE.") do |path|
    options[:status] = path
  end

  parser.on("--flatcam-exe PATH", "FlatCAM executable path. Default: #{DEFAULT_FLATCAM_EXE}.") do |path|
    options[:flatcam_exe] = path
  end

  parser.on("--timeout SECONDS", Integer, "Seconds to wait for FlatCAM to save. Default: 300.") do |seconds|
    options[:timeout] = seconds
  end

  parser.on("--allow-running-flatcam", "Allow another FlatCAM process to already be running.") do
    options[:allow_running_flatcam] = true
  end

  parser.on("--keep-open", "Do not close the FlatCAM process started by this script.") do
    options[:keep_open] = true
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

def tcl_unquote(value)
  value.gsub('\\"', '"').gsub("\\\\", "\\")
end

def newest_load_script
  Dir.glob(File.join(FLATCAM_DIR, "load_*.FlatScript")).max_by { |path| File.mtime(path) }
end

def parse_tcl_string(script_text, command)
  match = script_text.match(/^\s*#{Regexp.escape(command)}\s+"((?:\\.|[^"])*)"/)
  tcl_unquote(match[1]) if match
end

def parse_status_file(script_text)
  match = script_text.match(/^\s*set\s+STATUS_FILE\s+"((?:\\.|[^"])*)"/)
  tcl_unquote(match[1]) if match
end

def default_status_path(script_path)
  File.join(FLATCAM_DIR, "#{File.basename(script_path, ".FlatScript")}.status.txt")
end

def project_file_path(path)
  normalized = path.to_s.tr("\\", "/")
  if normalized.match?(/\A[A-Za-z]:\//) || normalized.start_with?("/cygdrive/")
    filesystem_path(normalized)
  else
    filesystem_path(File.expand_path(path, ROOT))
  end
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

def wait_for_project(project_path, status_path, timeout, started_at)
  deadline = Time.now + timeout
  last_status = nil
  last_size = nil
  stable_since = nil

  while Time.now < deadline
    last_status = File.read(status_path).strip if status_path && File.exist?(status_path)
    raise "FlatCAM reported an error:\n#{last_status}" if last_status&.include?("error:")

    if last_status&.include?("done") && File.file?(project_path)
      return true
    end

    if (!status_path || !File.exist?(status_path)) && File.file?(project_path) && File.mtime(project_path) >= started_at - 1
      size = File.size(project_path)
      if size == last_size
        stable_since ||= Time.now
        return true if Time.now - stable_since >= 3
      else
        last_size = size
        stable_since = Time.now
      end
    end

    sleep 2
  end

  status_note = if status_path && File.exist?(status_path)
                  File.read(status_path).strip
                elsif status_path
                  "status file was not created: #{flatcam_path(status_path)}"
                else
                  "no status file configured"
                end
  raise "Timed out waiting for #{flatcam_path(project_path)}.\nFlatCAM status: #{status_note}"
end

script_path = options[:script] ? File.expand_path(options[:script], ROOT) : newest_load_script
raise "No flatcam/load_*.FlatScript found. Run ruby prepare.rb ZIP 100 70 y first." unless script_path
raise "FlatCAM load script not found: #{script_path}" unless File.file?(script_path)

script_text = File.read(script_path)
project_path = options[:project] || parse_tcl_string(script_text, "save_project")
raise "Could not find save_project in #{script_path}" unless project_path

status_path = options[:status] || parse_status_file(script_text) || default_status_path(script_path)
project_path = project_file_path(project_path)
status_path = project_file_path(status_path)

if flatcam_running? && !options[:allow_running_flatcam]
  warn "FlatCAM.exe is already running. Close it first, or pass --allow-running-flatcam."
  exit 1
end

flatcam_exe = filesystem_path(options[:flatcam_exe])
raise "FlatCAM executable not found: #{flatcam_path(options[:flatcam_exe])}" unless File.exist?(flatcam_exe)

FileUtils.mkdir_p(File.dirname(project_path))
FileUtils.mkdir_p(File.dirname(status_path))
FileUtils.rm_f(status_path)

puts "FlatCAM script: #{flatcam_path(script_path)}"
puts "Project output: #{flatcam_path(project_path)}"
puts "Status file: #{flatcam_path(status_path)}"
puts "Launching FlatCAM beta..."

started_at = Time.now
before_pids = flatcam_pids
pid = spawn(flatcam_exe, "--shellfile=#{flatcam_path(script_path)}", out: :out, err: :err)
Process.detach(pid)

puts "Waiting up to #{options[:timeout]} seconds for FlatCAM to save the project..."
begin
  wait_for_project(project_path, status_path, options[:timeout], started_at)
ensure
  unless options[:keep_open]
    new_pids = flatcam_pids - before_pids
    stop_flatcam_pids(new_pids)
  end
end

puts "FlatCAM project saved: #{flatcam_path(project_path)}"

