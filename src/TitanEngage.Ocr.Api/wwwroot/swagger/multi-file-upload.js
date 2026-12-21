// Keep Swagger's request handling and replace only its binary-array editor.
function InvoiceMultiFilePlugin() {
    return {
        wrapComponents: {
            JsonSchema_array: (Original, system) => props => {
                const schema = props.schema;
                if (schema?.getIn(["items", "format"]) !== "binary") {
                    return system.React.createElement(Original, props);
                }

                const h = system.React.createElement;
                const files = Array.from(props.value || []).filter(file => file instanceof File);
                const errors = props.errors?.toArray?.() || [];
                return h("div", { className: "invoice-files" },
                    h("p", null, "Select 1–5 JPEG or PNG images (10 MB each). Hold Ctrl or Shift to select several images. They will be sent together in one request. Local handwriting recognition may take several minutes."),
                    h("input", {
                        type: "file", multiple: true,
                        accept: "image/jpeg,image/png,.jpg,.jpeg,.png",
                        "aria-label": "Invoice images (select multiple)",
                        disabled: props.disabled,
                        onChange: event => props.onChange(system.Im.List(Array.from(event.target.files)))
                    }),
                    h("p", { role: "status" }, `${files.length} image(s) selected — one JSON result.`),
                    h("ol", null, ...files.map((file, index) =>
                        h("li", { key: index }, `${file.name} (${(file.size / 1024 / 1024).toFixed(2)} MB)`))),
                    files.length > 5 ? h("p", { role: "alert" }, "Select at most 5 images before executing.") : null,
                    ...errors.map((error, index) => h("p", { key: index, role: "alert" }, String(error)))
                );
            }
        }
    };
}
