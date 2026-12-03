# Sourced by tests/run-autotest.sh and tests/update-references.sh once the headless host is built ($headless). It asks
# the engine itself whether wgpu finds a WebGPU adapter (tests/webgpu-probe.html), so the decision matches what the
# tests and the render step will see:
# 1. a driver of the machine (a Vulkan ICD such as Mesa's lavapipe, or GL such as llvmpipe): used as it is;
# 2. otherwise the software Vulkan driver SwiftShader that Playwright's Chromium brings (the browser of the Playwright
#    test, in ~/.cache/ms-playwright of the agent image): made visible to wgpu through VK_ICD_FILENAMES and a folder that
#    holds only Chromium's Vulkan loader, put first on LD_LIBRARY_PATH; both stay exported for the tests and the render step;
# 3. otherwise none.
# Sets webgpu_adapter (the adapter's name; empty: none) and webgpu_driver (how it was found), and exports
# MANAGEDWEBENGINE_REFERENCE_VARIANT=no-adapter without an adapter, so the render comparison takes the
# <page>.no-adapter.png references where a page has one.
webgpu_probe() {
  local folder
  folder=$(mktemp -d)
  timeout 60 dotnet "$headless" render tests/webgpu-probe.html --out "$folder/probe.png" --width 64 --height 64 --console 2>/dev/null \
    | sed -n 's/^\[console\.log\] webgpu-probe: adapter \(.*\) (file:.*$/\1/p' | head -1 || true
  rm -rf "$folder"
}

webgpu_driver=""
webgpu_adapter=$(webgpu_probe)
if [ -n "$webgpu_adapter" ]; then
  webgpu_driver="a driver of this machine"
else
  for icd in "$HOME"/.cache/ms-playwright/chromium*/chrome-linux*/vk_swiftshader_icd.json; do
    [ -f "$icd" ] || continue
    loader_folder=$(mktemp -d)
    ln -s "$(dirname "$icd")/libvulkan.so.1" "$loader_folder/libvulkan.so.1"
    export VK_ICD_FILENAMES="$icd"
    export LD_LIBRARY_PATH="$loader_folder${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
    webgpu_adapter=$(webgpu_probe)
    if [ -n "$webgpu_adapter" ]; then
      webgpu_driver="SwiftShader (software Vulkan) of Playwright's Chromium, \`$(dirname "$icd")\`"
      break
    fi
    unset VK_ICD_FILENAMES
    export LD_LIBRARY_PATH="${LD_LIBRARY_PATH#"$loader_folder"}"
    export LD_LIBRARY_PATH="${LD_LIBRARY_PATH#:}"
  done
fi
if [ -z "$webgpu_adapter" ]; then
  export MANAGEDWEBENGINE_REFERENCE_VARIANT=no-adapter
fi
