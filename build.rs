fn main() {
    slint_build::compile("ui/settings.slint").expect("ui/settings.slint should compile");

    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("windows") {
        // The icon (resource 1, which the tray uses too) and the version, which the installer reads.
        let mut resource = winresource::WindowsResource::new();
        resource.set_icon("Lupa.ico").set("ProductName", "Lupa").set("FileDescription", "Lupa");
        resource.compile().expect("the icon and version should be added");
        println!("cargo:rerun-if-changed=Lupa.ico");
    }
}
