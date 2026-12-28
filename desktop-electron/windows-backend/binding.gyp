{
  "targets": [{
    "target_name": "backend_host",
    "sources": ["host.cc"],
    "conditions": [["OS=='win' and target_arch=='x64'", {
      "msvs_settings": { "VCCLCompilerTool": { "AdditionalOptions": ["/arch:SSE2"] } }
    }]]
  }]
}
