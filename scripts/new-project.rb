#!/usr/bin/env ruby
# frozen_string_literal: true

require "fileutils"
require "optparse"
require "rbconfig"
require "shellwords"

$stdout.sync = true
$stderr.sync = true

ROOT = File.expand_path("..", __dir__)
VENV_PYTHON_CANDIDATES = [
  File.join(ROOT, ".venv", "bin", "python"),
  File.join(ROOT, ".venv", "Scripts", "python.exe")
].freeze
PYTHON = ENV["PCB_CAM_PYTHON"] || VENV_PYTHON_CANDIDATES.find { |path| File.exist?(path) } || VENV_PYTHON_CANDIDATES.first
# The starter and PCB template are versioned with this repository so a fresh
# checkout does not depend on the old Desktop/project working directory.
BUNDLED_PROJECT_STARTER = File.join(ROOT, "tools", "project_starter", "bin", "project-starter")
PROJECT_STARTER = ENV["PCB_CAM_LEGACY_NEW_PROJECT"] || begin
  candidates = [
    BUNDLED_PROJECT_STARTER,
    File.expand_path("~/Desktop/project/scripts/new-project.rb"),
    "/cygdrive/c/Users/taf2/Desktop/project/scripts/new-project.rb",
    "C:/Users/taf2/Desktop/project/scripts/new-project.rb"
  ]
  candidates.find { |path| File.file?(path) }
end
POWERSHELL = ENV["PCB_CAM_POWERSHELL"] || begin
  candidates = [
    "C:/Windows/System32/WindowsPowerShell/v1.0/powershell.exe",
    "C:/Program Files/PowerShell/7/pwsh.exe"
  ]
  candidates.find { |path| File.file?(path) } || "powershell.exe"
end
BASH = ENV["PCB_CAM_BASH"] || "bash"
# The legacy prep scripts name the coordinate being reflected, not the
# physical mirror line. Reflecting Y coordinates is a physical X-axis flip.
BOTTOM_REFLECTED_COORDINATE = "y"

def abort_usage
  warn "Usage: ruby scripts/new-project.rb [--carvera-upload] [--carvera-host HOST] [--carvera-port PORT] [--carvera-folder FOLDER] PROJECT_PATH GERBER_ZIP"
  warn "Debug: ruby scripts/new-project.rb flatprj PROJECT_PATH [--output PATH]"
  exit 1
end

def truthy?(value)
  %w[1 true yes on].include?(value.to_s.downcase)
end

def require_python!
  return if File.exist?(PYTHON)

  warn "Python runtime not found: #{PYTHON}"
  warn "Create it with: python -m venv .venv && #{VENV_PYTHON_CANDIDATES.first} -m pip install -r requirements.txt"
  exit 1
end

def run_gen_all!(project_path)
  shell_script = File.join(project_path, "scripts", "gen.all.sh")
  powershell_script = File.join(project_path, "scripts", "gen.all.ps1")

  if File.file?(shell_script) && (!RUBY_PLATFORM.match?(/mswin|mingw/) || !File.file?(powershell_script))
    run!(BASH, "scripts/gen.all.sh", chdir: project_path)
  elsif File.file?(powershell_script)
    run!(
      POWERSHELL,
      "-NoLogo",
      "-NoProfile",
      "-NonInteractive",
      "-ExecutionPolicy",
      "Bypass",
      "-File",
      "scripts/gen.all.ps1",
      chdir: project_path
    )
  else
    abort "Generated CNC build script not found: #{shell_script} or #{powershell_script}"
  end
end

def run!(*command, chdir: nil)
  display = chdir ? "(cd #{Shellwords.escape(chdir)} && #{Shellwords.join(command)})" : Shellwords.join(command)
  puts display
  ok = chdir ? system(*command, chdir: chdir) : system(*command)
  abort "Command failed: #{display}" unless ok
end

def project_slug(zip_path)
  File.basename(zip_path, ".zip")
      .sub(/\AGerber_/, "")
      .sub(/_PCB_.*\z/, "")
      .gsub(/[^A-Za-z0-9_-]+/, "_")
      .gsub(/\A_+|_+\z/, "")
end

def refresh_existing_project(project_path, zip_path)
  prepare = File.join(project_path, "prepare.rb")
  unless File.file?(prepare)
    empty = Dir.children(project_path).empty?
    lines = [
      "#{project_path} already exists, but #{empty ? "it is empty" : "it has no prepare.rb"}, " \
        "so it is not a pcb-cam project this tool can refresh.",
    ]
    lines << "This is usually left over from an earlier run that did not finish scaffolding." if empty
    lines << "Delete this folder and try again, or pick a different project name / output folder."
    abort lines.join("\n")
  end

  target_zip = File.join(project_path, File.basename(zip_path))
  FileUtils.cp(zip_path, target_zip) unless File.expand_path(zip_path) == File.expand_path(target_zip)
  run!(
    RbConfig.ruby,
    "prepare.rb",
    File.basename(target_zip),
    "100",
    "70",
    BOTTOM_REFLECTED_COORDINATE,
    chdir: project_path
  )
end

def scaffold_new_project(project_path, zip_path)
  unless PROJECT_STARTER && File.file?(PROJECT_STARTER)
    abort "PCB project starter not found. Expected: #{BUNDLED_PROJECT_STARTER}. Set PCB_CAM_LEGACY_NEW_PROJECT for a custom starter."
  end

  run!(
    RbConfig.ruby,
    PROJECT_STARTER,
    "--no-flatcam-project",
    "--mirror-axis",
    BOTTOM_REFLECTED_COORDINATE,
    project_path,
    zip_path
  )
end

if ARGV.first == "flatprj"
  require_python!
  exec PYTHON, "-m", "pcb_cam", *ARGV
end

options = {
  carvera_upload: truthy?(ENV["PCB_CAM_CARVERA_UPLOAD"]),
  carvera_host: ENV.fetch("PCB_CAM_CARVERA_HOST", "192.168.1.27"),
  carvera_port: Integer(ENV.fetch("PCB_CAM_CARVERA_PORT", "2222")),
  carvera_folder: ENV["PCB_CAM_CARVERA_FOLDER"]
}

OptionParser.new do |parser|
  parser.on("--carvera-upload", "Create a Carvera work folder and upload cut/*.nc files") { options[:carvera_upload] = true }
  parser.on("--carvera-host HOST", "Carvera IP or hostname") { |value| options[:carvera_host] = value }
  parser.on("--carvera-port PORT", Integer, "Carvera Controller TCP port") { |value| options[:carvera_port] = value }
  parser.on("--carvera-folder FOLDER", "Folder below /sd on the Carvera") { |value| options[:carvera_folder] = value }
end.parse!

require_python!

abort_usage unless ARGV.length == 2

project_path = File.expand_path(ARGV[0])
zip_path = File.expand_path(ARGV[1])

abort "Gerber zip not found: #{zip_path}" unless File.file?(zip_path)
abort "Expected a .zip Gerber export: #{zip_path}" unless File.extname(zip_path).downcase == ".zip"

if File.directory?(project_path)
  refresh_existing_project(project_path, zip_path)
else
  scaffold_new_project(project_path, zip_path)
end

flatcam_project = File.join(project_path, "Project_#{project_slug(zip_path)}_start.FlatPrj")
run!(PYTHON, "-m", "pcb_cam", "flatprj", project_path, "--output", flatcam_project)

run_gen_all!(project_path)

if options[:carvera_upload]
  upload_command = [
    PYTHON,
    "-m",
    "pcb_cam",
    "carvera-upload",
    project_path,
    "--host",
    options[:carvera_host],
    "--port",
    options[:carvera_port].to_s
  ]
  upload_command += ["--remote-folder", options[:carvera_folder]] if options[:carvera_folder]
  run!(*upload_command)
end

puts "FlatCAM project: #{flatcam_project}"
puts "Carvera NC files: #{File.join(project_path, 'cut')}"
puts "Carvera upload: complete" if options[:carvera_upload]
puts "Board flip after step 4: rotate across the physical X axis (top edge swaps with bottom edge)."
