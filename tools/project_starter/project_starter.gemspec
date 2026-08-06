# frozen_string_literal: true

require_relative "lib/project_starter"

Gem::Specification.new do |spec|
  spec.name = "project_starter"
  spec.version = ProjectStarter::VERSION
  spec.authors = ["taf2"]
  spec.summary = "A small CLI for starting new project folders."
  spec.description = "Creates a starter project folder with common files, optional language templates, and git initialization."
  spec.files = Dir["bin/*", "lib/**/*.rb", "templates/**/*", "README.md"]
  spec.bindir = "bin"
  spec.executables = ["project-starter"]
  spec.require_paths = ["lib"]
  spec.required_ruby_version = ">= 3.1"
end

