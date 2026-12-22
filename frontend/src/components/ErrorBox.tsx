export function ErrorBox({ message }: { message: string }) {
  return (
    <div className="error-box" role="alert">
      <strong>Serverlə əlaqə alınmadı.</strong> Backend işləyir? ({message})
    </div>
  );
}
